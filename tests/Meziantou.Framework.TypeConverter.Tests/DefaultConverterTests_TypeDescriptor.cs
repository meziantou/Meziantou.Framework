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

    // Returns no value, to exercise the conversion to Nullable<T> of a null value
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
    public void TryConvert_TypeConverter_NullValueToNullable_IsDefault()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("abc", typeof(LooseStruct?), cultureInfo, out var value);
        Assert.True(converted);
        Assert.IsType<LooseStruct>(value);
        Assert.Equal(default(LooseStruct), value);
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

        var converter = new DefaultConverter();
        foreach (var type in NumberTypes)
        {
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

    [Fact]
    public void TryConvert_TextToNumber_CustomTypeConverterOfTheNumberType()
    {
        // The registration is global: the converter behaves as the default one for the other texts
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
