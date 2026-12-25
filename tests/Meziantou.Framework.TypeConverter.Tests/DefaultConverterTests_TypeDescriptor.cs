using System.ComponentModel;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public sealed class DefaultConverterTests_TypeDescriptor
{
    private sealed class CustomTypeConverter : TypeConverter
    {
        public static Dummy Instance { get; } = new Dummy();

        public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType)
        {
            return sourceType == typeof(int);
        }

        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        {
            return Instance;
        }

        public override bool CanConvertTo(ITypeDescriptorContext? context, Type? destinationType)
        {
            return destinationType == typeof(int);
        }

        public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
        {
            return 10;
        }
    }

    [TypeConverter(typeof(CustomTypeConverter))]
    private sealed class Dummy
    {
    }

    private sealed class ThrowingTypeConverter : TypeConverter
    {
        public override bool CanConvertTo(ITypeDescriptorContext? context, Type? destinationType) => true;

        public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
        {
            throw new InvalidOperationException("This converter always throws");
        }
    }

    [TypeConverter(typeof(ThrowingTypeConverter))]
    private sealed class ThrowingDummy
    {
        public override string ToString() => "fallback";
    }

    // Returns no value, as the converters of System.Drawing.Point, Size and Rectangle do for an empty text
    private sealed class LooseTypeConverter : TypeConverter
    {
        public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string);

        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) => null;
    }

    [TypeConverter(typeof(LooseTypeConverter))]
    private struct LooseStruct
    {
        public int Value { get; set; }
    }

    [Fact]
    public void TryConvert_TypeConverter_NullValueToValueType_IsNotConverted()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        Assert.False(converter.TryChangeType("abc", cultureInfo, out LooseStruct value));
        Assert.Equal(default, value);

        // The conversion to Nullable<T> fails when the conversion to T fails
        Assert.False(converter.TryChangeType("abc", typeof(LooseStruct?), cultureInfo, out var nullableValue));
        Assert.Null(nullableValue);

        var defaultValue = new LooseStruct { Value = 1 };
        Assert.Equal(defaultValue, converter.ChangeType("abc", defaultValue, cultureInfo));
    }

    [Fact]
    public void TryConvert_TypeConverter_EmptyTextToPoint_IsNotConverted()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        Assert.False(converter.TryChangeType("", cultureInfo, out System.Drawing.Point value));
        Assert.Equal(default, value);
        Assert.Equal(new System.Drawing.Point(1, 2), converter.ChangeType("", new System.Drawing.Point(1, 2), cultureInfo));

        Assert.True(converter.TryChangeType("3, 4", cultureInfo, out value));
        Assert.Equal(new System.Drawing.Point(3, 4), value);
    }

    // The converter of the type returns null, so the next rule is used
    [TypeConverter(typeof(LooseTypeConverter))]
    private readonly struct LooseStructWithOperator(string text)
    {
        public string Text { get; } = text;

        public static implicit operator LooseStructWithOperator(string text) => new(text);
    }

    [Fact]
    public void TryConvert_TypeConverter_NullValueToValueType_UsesTheNextRule()
    {
        var converter = new DefaultConverter();
        Assert.True(converter.TryChangeType("abc", CultureInfo.InvariantCulture, out LooseStructWithOperator value));
        Assert.Equal("abc", value.Text);
    }

    [Fact]
    public void TryConvert_TypeConverter_ConvertTo()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(new Dummy(), cultureInfo, out int value);
        Assert.True(converted);
        Assert.Equal(10, value);
    }

    [Fact]
    public void TryConvert_TypeConverter_ConvertFrom()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(1, cultureInfo, out Dummy? value);
        Assert.True(converted);
        Assert.Equal(CustomTypeConverter.Instance, value);
    }

    [Fact]
    public void TryConvert_TypeConverter_ConvertFrom_NoMatchingTypeConverter()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;

        var converted = converter.TryChangeType("", cultureInfo, out Dummy? _);
        Assert.False(converted);
    }

    // TypeConverter.CanConvertTo(typeof(string)) returns true by default for every type,
    // so an exception thrown by a user converter used to escape TryChangeType
    [Fact]
    public void TryConvert_ToString_ThrowingTypeConverter_DoesNotThrow()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(new ThrowingDummy(), cultureInfo, out string? value);
        Assert.True(converted);
        Assert.Equal("fallback", value);
    }

    // The two-argument TypeConverter.ConvertTo overload is hardcoded to CultureInfo.CurrentCulture,
    // so the provider passed by the caller used to be ignored.
    // A custom separator keeps this independent of the available ICU data, so it also runs
    // under InvariantGlobalization, and it cannot pass by accidentally matching the ambient culture.
    [Fact]
    public void TryConvert_NumberToString_UsesTheProviderNumberFormat()
    {
        var converter = new DefaultConverter();
        var provider = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        provider.NumberFormat.NumberDecimalSeparator = "#";

        Assert.True(converter.TryChangeType(1234.56m, provider, out string? decimalValue));
        Assert.Equal("1234#56", decimalValue);

        Assert.True(converter.TryChangeType(1234.5d, provider, out string? doubleValue));
        Assert.Equal("1234#5", doubleValue);

        Assert.True(converter.TryChangeType(1234.5f, provider, out string? floatValue));
        Assert.Equal("1234#5", floatValue);
    }

    // A TypeConverter only takes a CultureInfo, so a provider that is not a culture used to be replaced by the current culture
    [Fact]
    public void TryConvert_ToString_ProviderIsNotACulture_UsesTheProvider()
    {
        var currentCulture = CultureInfo.CurrentCulture;
        try
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = ";";
            culture.DateTimeFormat.DateSeparator = "_";
            CultureInfo.CurrentCulture = culture;

            var converter = new DefaultConverter();
            var numberFormat = new NumberFormatInfo { NumberDecimalSeparator = "#" };
            foreach (var number in new object[] { 12.5d, 12.5f, 12.5m, (Half)12.5 })
            {
                Assert.Equal("12#5", converter.ChangeType<string?>(number, defaultValue: null, numberFormat));
                Assert.Equal("12.5", converter.ChangeType<string?>(number, defaultValue: null, NumberFormatInfo.InvariantInfo));
                Assert.Equal("12;5", converter.ChangeType<string?>(number, defaultValue: null, provider: null));
            }

            var dateTimeFormat = new DateTimeFormatInfo { ShortDatePattern = "yyyy/M/d", DateSeparator = "~", LongTimePattern = "H:mm:ss" };
            Assert.Equal("2020~7~2 3:04:05", converter.ChangeType<string?>(new DateTime(2020, 7, 2, 3, 4, 5), defaultValue: null, dateTimeFormat));
            Assert.Equal("2020~7~2", converter.ChangeType<string?>(new DateTime(2020, 7, 2), defaultValue: null, dateTimeFormat));
            Assert.Equal("2020~7~2 3:04:05 +00:00", converter.ChangeType<string?>(new DateTimeOffset(2020, 7, 2, 3, 4, 5, TimeSpan.Zero), defaultValue: null, dateTimeFormat));
            Assert.Equal("2020~7~2", converter.ChangeType<string?>(new DateOnly(2020, 7, 2), defaultValue: null, dateTimeFormat));
            Assert.Equal("3:04:05", converter.ChangeType<string?>(new TimeOnly(3, 4, 5), defaultValue: null, dateTimeFormat));

            // The provider has no format for these values
            Assert.Equal("1234;5", converter.ChangeType<string?>(1234.5d, defaultValue: null, dateTimeFormat));
            Assert.Equal("07_02_2020 03:04:05", converter.ChangeType<string?>(new DateTime(2020, 7, 2, 3, 4, 5), defaultValue: null, numberFormat));
        }
        finally
        {
            CultureInfo.CurrentCulture = currentCulture;
        }
    }

    // The converters of the dates use another format for the invariant culture, but not for a copy of it
    [Fact]
    public void TryConvert_DateToString_ProviderWithoutDateFormat_UsesTheCurrentCulture()
    {
        var currentCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            var converter = new DefaultConverter();
            foreach (var provider in new IFormatProvider?[] { null, CultureInfo.InvariantCulture, NumberFormatInfo.InvariantInfo })
            {
                Assert.Equal("2020-07-02", converter.ChangeType<string?>(new DateTime(2020, 7, 2), defaultValue: null, provider));
                Assert.Equal("2020-07-02", converter.ChangeType<string?>(new DateOnly(2020, 7, 2), defaultValue: null, provider));
                Assert.Equal("2020-07-02 +00:00", converter.ChangeType<string?>(new DateTimeOffset(2020, 7, 2, 0, 0, 0, TimeSpan.Zero), defaultValue: null, provider));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = currentCulture;
        }
    }

    private sealed class Length(int value) : IFormattable
    {
        public override string ToString() => ToString(format: null, formatProvider: null);

        public string ToString(string? format, IFormatProvider? formatProvider)
        {
            var unit = formatProvider?.GetFormat(typeof(Length)) as string ?? "m";
            return value.ToString(format, formatProvider) + unit;
        }
    }

    private sealed class LengthFormatProvider(NumberFormatInfo? numberFormat) : IFormatProvider
    {
        public object? GetFormat(Type? formatType)
        {
            if (formatType == typeof(Length))
                return "cm";

            return formatType == typeof(NumberFormatInfo) ? numberFormat : null;
        }
    }

    [Fact]
    public void TryConvert_ToString_CustomFormatProvider_UsesTheProvider()
    {
        var converter = new DefaultConverter();
        var value = new Length(-5);
        Assert.Equal("~5cm", converter.ChangeType<string?>(value, defaultValue: null, new LengthFormatProvider(new NumberFormatInfo { NegativeSign = "~" })));
        Assert.Equal("-5cm", converter.ChangeType<string?>(value, defaultValue: null, new LengthFormatProvider(numberFormat: null)));
        Assert.Equal("-5m", converter.ChangeType<string?>(value, defaultValue: null, CultureInfo.InvariantCulture));
    }

    // The same behaviour against real culture data, which needs ICU
    [Theory]
    [InlineData("fr-FR", "1234,56")]
    [InlineData("en-US", "1234.56")]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void TryConvert_DecimalToString_UsesTheProvider(string cultureName, string expected)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.GetCultureInfo(cultureName);
        var converted = converter.TryChangeType(1234.56m, cultureInfo, out string? value);
        Assert.True(converted);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("fr-FR", "02/01/2020")]
    [InlineData("en-US", "1/2/2020")]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void TryConvert_DateTimeToString_UsesTheProvider(string cultureName, string expected)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.GetCultureInfo(cultureName);
        var converted = converter.TryChangeType(new DateTime(2020, 1, 2), cultureInfo, out string? value);
        Assert.True(converted);
        Assert.Equal(expected, value);
    }

    private static readonly Type[] NumberTypes =
    [
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal),
    ];

    // Its text is only converted by the last TypeConverter fallback
    private sealed class TextValue(string text)
    {
        public override string ToString() => text;
    }

    // TryChangeType must accept every text that the TypeConverter of the number type accepts
    [Theory]
    [InlineData(" 42 ")]
    [InlineData("\u00A042\u00A0")] // Trimmed by the TypeConverter, but not by the TryParse methods
    [InlineData("\u00A0-1.5\u00A0")]
    [InlineData("\u00A0-1;5\u00A0")]
    [InlineData("#FF")]
    [InlineData(" #7f ")]
    [InlineData("#")]
    [InlineData("#XY")]
    [InlineData("0x1F")]
    [InlineData(" 0X1F ")]
    [InlineData("&hFF")]
    [InlineData("&H7f")]
    [InlineData("(42)")]
    [InlineData("1,000")]
    [InlineData("1e5")]
    [InlineData("300")]
    [InlineData("5000000000")]
    [InlineData("79228162514264337593543950336")]
    [InlineData("1e400")]
    [InlineData("NaN")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("  ")]
    public void TryConvert_TextToNumber_AcceptsTheTextsOfTheTypeConverter(string text)
    {
        var customCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        customCulture.NumberFormat.NumberDecimalSeparator = ";";

        foreach (var type in NumberTypes)
        {
            CheckTextsOfTheTypeConverter(text, type, customCulture);
        }
    }

    [Theory]
    [InlineData(typeof(int), "#FF", 255)]
    [InlineData(typeof(int), "&hFF", 255)]
    [InlineData(typeof(int), "\u00A042\u00A0", 42)]
    [InlineData(typeof(long), "#FF", 255L)]
    [InlineData(typeof(byte), "#FF", (byte)255)]
    [InlineData(typeof(double), "\u00A01.5\u00A0", 1.5d)]
    [InlineData(typeof(bool), "#FF", true)]
    [InlineData(typeof(bool), "&h0", false)]
    public void TryConvert_TextOnlyAcceptedByTheTypeConverter(Type type, string text, object expected)
    {
        var converter = new DefaultConverter();
        Assert.True(converter.TryChangeType(text, type, CultureInfo.InvariantCulture, out var value));
        Assert.Equal(expected, value);
    }

    private static readonly Type[] ParsedTypes =
    [
        typeof(bool), typeof(char), typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(DayOfWeek), typeof(FileAttributes), typeof(UInt64Flags),
    ];

    [Flags]
    private enum UInt64Flags : ulong
    {
        None = 0,
        First = 1,
        Last = 1UL << 63,
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("  ")]
    [InlineData(" x ")]
    [InlineData("\u00A0x\u00A0")]
    [InlineData("\u00A0true\u00A0")]
    [InlineData("true\0")]
    [InlineData("{00000000-0000-0000-0000-000000000001}")]
    [InlineData("\u00A000000000-0000-0000-0000-000000000001\u00A0")]
    [InlineData("\u00A02020-01-02T03:04:05\u00A0")]
    [InlineData("2020-01-02T03:04:05+01:00")]
    [InlineData("01~02~2020")]
    [InlineData("0001-01-01")]
    [InlineData("9999-12-31T23:59:59")]
    [InlineData("\u00A01.02:03:04\u00A0")]
    [InlineData("99999999.00:00:00")]
    [InlineData("Friday")]
    [InlineData("1,2")]
    [InlineData("ReadOnly, 2")]
    [InlineData("ReadOnly,")]
    [InlineData("ReadOnly, abc")]
    [InlineData("First, 9223372036854775808")]
    [InlineData("99999999999999999999, 1")]
    public void TryConvert_TextToValue_AcceptsTheTextsOfTheTypeConverter(string text)
    {
        var customCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        customCulture.DateTimeFormat.DateSeparator = "~";

        foreach (var type in ParsedTypes)
        {
            CheckTextsOfTheTypeConverter(text, type, customCulture);
        }
    }

    private static void CheckTextsOfTheTypeConverter(string text, Type type, CultureInfo customCulture)
    {
        var converter = new DefaultConverter();
        foreach (var culture in new[] { CultureInfo.InvariantCulture, customCulture, null })
        {
            object? expected;
            try
            {
                expected = TypeDescriptor.GetConverter(type).ConvertFrom(context: null, culture, text);
            }
            catch
            {
                expected = null;
            }

            foreach (var input in new object[] { text, new TextValue(text) })
            {
                var converted = converter.TryChangeType(input, type, culture, out var value);
                if (expected is not null)
                {
                    Assert.True(converted);
                    Assert.Equal(expected, value);
                }
                else if (!converted)
                {
                    Assert.Equal(Activator.CreateInstance(type), value);
                }
            }
        }
    }

    // A TypeConverter only takes a CultureInfo: with another provider, it uses the current culture
    [Fact]
    public void TryConvert_TextToNumber_ProviderIsNotACulture_FallsBackToTheCurrentCulture()
    {
        var currentCulture = CultureInfo.CurrentCulture;
        try
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.NumberFormat.NumberDecimalSeparator = ";";
            CultureInfo.CurrentCulture = culture;

            var converter = new DefaultConverter();
            Assert.True(converter.TryChangeType("1;5", NumberFormatInfo.InvariantInfo, out double value));
            Assert.Equal(1.5d, value);
        }
        finally
        {
            CultureInfo.CurrentCulture = currentCulture;
        }
    }

    private sealed class CustomSByteConverter : SByteConverter
    {
        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        {
            if (value is "custom text")
                return (sbyte)12;

            return base.ConvertFrom(context, culture, value);
        }
    }

    // The registration is global, and TypeDescriptor can lose it when another test gets a converter at the same time
    [Fact(DisableParallelization = true)]
    public void TryConvert_TextToNumber_CustomTypeConverterOfTheNumberType()
    {
        var provider = TypeDescriptor.AddAttributes(typeof(sbyte), new TypeConverterAttribute(typeof(CustomSByteConverter)));
        try
        {
            var converter = new DefaultConverter();
            Assert.True(converter.TryChangeType("custom text", CultureInfo.InvariantCulture, out sbyte value));
            Assert.Equal((sbyte)12, value);

            Assert.True(converter.TryChangeType(new TextValue("custom text"), CultureInfo.InvariantCulture, out value));
            Assert.Equal((sbyte)12, value);
        }
        finally
        {
            TypeDescriptor.RemoveProvider(provider, typeof(sbyte));
        }
    }

    [Fact]
    public void TryConvert_OverflowingNumber()
    {
        var converter = new DefaultConverter();
        Assert.False(converter.TryChangeType(5_000_000_000L, CultureInfo.InvariantCulture, out int value));
        Assert.Equal(0, value);
    }
}
