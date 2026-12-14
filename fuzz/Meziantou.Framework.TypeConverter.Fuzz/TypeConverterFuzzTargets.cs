using System.ComponentModel;
using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.TypeConverterFuzz;

/// <summary>
/// Converting a value to <see cref="Nullable{T}"/> agrees with converting it to <c>T</c>: a blank text is <see langword="null"/>,
/// and any other value, a text or not, gives the same result, boxed as a <c>T</c>. Converting a text to a number accepts the
/// texts of the <see cref="TypeConverter"/> of the number, and converting a text to bytes agrees with the decoders of <see cref="Convert"/>.
/// </summary>
public static class TypeConverterFuzzTargets
{
    [Flags]
    private enum SampleFlags
    {
        None = 0x0,
        Option1 = 0x1,
        Option2 = 0x2,
        Option3 = 0x4,
    }

    private static readonly Type[] ValueTypes =
    [
        typeof(bool), typeof(byte), typeof(sbyte), typeof(char), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
        typeof(float), typeof(double), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid), typeof(DayOfWeek), typeof(SampleFlags),
    ];

    private static readonly Type[] NullableTypes = [.. ValueTypes.Select(type => typeof(Nullable<>).MakeGenericType(type))];

    private static readonly string[] Tokens =
    [
        "0", "1", "9", "-", "+", ".", ",", ":", "/", " ", "\t", "e", "E", "0x", "true", "false", "True", "NaN", "Infinity", "T", "Z", "00:00:00", "2020-01-02", "2020-01-02T03:04:05+01:00",
        "00000000-0000-0000-0000-000000000000", "{", "}", "Friday", "Monday", "None", "Option1", "Option2", "Option3", "Option1, Option3", "255", "256", "-129", "4294967296", "9223372036854775808",
    ];

    private static readonly string[] Examples =
    [
        "", " ", "\t", "42", "-1", "3000000000", "255", "300", "true", "False", "1.5", "1e3", "NaN", "x", "abc", "Option2", "Option1, Option3", "Option9", "4", "Friday", "friday", "7",
        "2020-01-02", "2020-01-02T03:04:05+01:00", "1.02:03:04", "00000000-0000-0000-0000-000000000001", "79228162514264337593543950336", "fr-FR", "0x2",
    ];

    private static readonly Type[] NumberTypes =
    [
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal),
    ];

    private static readonly CultureInfo[] NumberCultures = [CultureInfo.InvariantCulture, CreateCustomCulture()];

    private static readonly string[] NumberTokens =
    [
        "0", "1", "9", "-", "+", "~", ".", ",", ";", "_", " ", "\t", "\u00A0", "e", "E", "(", ")", "#", "0x", "0X", "&h", "&H", "FF", "7f", "NaN", "Infinity",
        "127", "128", "255", "256", "32768", "65536", "2147483648", "4294967296", "9223372036854775808", "18446744073709551616", "79228162514264337593543950336",
    ];

    private static readonly string[] NumberExamples =
    [
        "", "  ", " 42 ", "\u00A042\u00A0", "\u00A01.5\u00A0", "~1;5", "#FF", " #7f ", "#", "#-1", "0x1F", " 0X1F ", "&hFF", "&H", "(42)", "1,000", "1e5", "1e400", "NaN",
        "abc", "true", "yes", "300", "-1", "5000000000", "79228162514264337593543950336",
    ];

    private static readonly string[] BytesTokens =
    [
        "0x", "0X", "00", "0A", "1b", "FF", "G", "A", "AQ==", "AQI=", "AQID", "AQIDBA==", "=", "==", "+", "/", "-", "_", " ", "\t", "\r\n", "\u00A0",
    ];

    private static readonly string[] BytesExamples =
    [
        "", "   ", "AQ==", "AQ", "AQ ID BA==", "AQIDBA===", "AQIDBA==", "AQIDBA=", "0x", "0x0", "0xGG", "0X0a1b", "0x0A 1B", "0A1B2C", "0a1b", "ab cd", "not base64", "\u00E9",
        new('A', 256), new('A', 257), new('A', 258), new('A', 400), "0x" + new string('F', 600), new('F', 602),
    ];

    /// <summary>
    /// The input is a text, converted to each value type and to its nullable type. Its length, and the numbers it
    /// represents, are converted too, as values that are not texts.
    /// </summary>
    [FuzzTarget("typeconverter-nullable")]
    [FuzzSeedSource(nameof(GetNullableSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Nullable(string text)
    {
        var provider = CultureInfo.InvariantCulture;
        for (var i = 0; i < ValueTypes.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                var valueType = ValueTypes[i];
                var nullableSuccess = ConvertUtilities.DefaultConverter.TryChangeType(text, NullableTypes[i], provider, out var nullableValue);
                FuzzAssert.True(nullableSuccess, $"A blank text is not converted to {valueType}?");
                FuzzAssert.True(nullableValue is null, $"A blank text is not converted to null for {valueType}?");
                continue;
            }

            AssertNullableAgrees(text, i, provider);
        }

        var inputs = new List<object> { text.Length };
        if (long.TryParse(text, NumberStyles.Integer, provider, out var int64Value))
        {
            inputs.Add(int64Value);
            if (int64Value is >= int.MinValue and <= int.MaxValue)
            {
                inputs.Add((int)int64Value);
            }
        }

        if (double.TryParse(text, NumberStyles.Float, provider, out var doubleValue))
        {
            inputs.Add(doubleValue);
        }

        foreach (var input in inputs)
        {
            for (var i = 0; i < ValueTypes.Length; i++)
            {
                AssertNullableAgrees(input, i, provider);
            }
        }
    }

    private static void AssertNullableAgrees(object input, int typeIndex, IFormatProvider provider)
    {
        var converter = ConvertUtilities.DefaultConverter;
        var valueType = ValueTypes[typeIndex];
        var inputType = input.GetType();
        var nullableSuccess = converter.TryChangeType(input, NullableTypes[typeIndex], provider, out var nullableValue);
        var success = converter.TryChangeType(input, valueType, provider, out var value);
        FuzzAssert.True(success == nullableSuccess, $"The conversions of a {inputType} to {valueType} and to {valueType}? disagree");
        if (!success)
        {
            FuzzAssert.True(nullableValue is null, $"A failed conversion of a {inputType} to {valueType}? returns a value");
            return;
        }

        FuzzAssert.True(nullableValue is not null && nullableValue.GetType() == valueType, $"The conversion of a {inputType} to {valueType}? does not return a {valueType}");
        FuzzAssert.True(Equals(value, nullableValue), $"The conversions of a {inputType} to {valueType} and to {valueType}? return different values");
    }

    /// <summary>
    /// The input is a text, converted to each number type, as a string and as the text of another object. The converter skips
    /// the <see cref="TypeConverter"/> of the type when it would throw: every text the <see cref="TypeConverter"/> accepts must be converted.
    /// </summary>
    [FuzzTarget("typeconverter-number")]
    [FuzzSeedSource(nameof(GetNumberSeeds))]
    [FuzzDictionary(nameof(NumberTokens))]
    internal static void Number(string text)
    {
        foreach (var culture in NumberCultures)
        {
            foreach (var type in NumberTypes)
            {
                object? expected;
                try
                {
                    expected = TypeDescriptor.GetConverter(type).ConvertFrom(context: null, culture, text);
                }
                catch (Exception)
                {
                    expected = null;
                }

                AssertNumber(text, type, culture, expected);
                AssertNumber(new TextValue(text), type, culture, expected);
            }
        }
    }

    private static void AssertNumber(object input, Type type, CultureInfo culture, object? expected)
    {
        var success = ConvertUtilities.DefaultConverter.TryChangeType(input, type, culture, out var value);
        if (expected is not null)
        {
            FuzzAssert.True(success, $"A {input.GetType()} the TypeConverter of {type} accepts is not converted");
            FuzzAssert.True(Equals(expected, value), $"The conversion of a {input.GetType()} to {type} does not return the value of its TypeConverter");
        }
        else if (!success)
        {
            FuzzAssert.True(Equals(Activator.CreateInstance(type), value), $"A failed conversion of a {input.GetType()} to {type} does not return the default value");
        }
    }

    /// <summary>The input is a text, converted to bytes: base64 unless it has a 0x prefix, then hexadecimal.</summary>
    [FuzzTarget("typeconverter-bytes")]
    [FuzzSeedSource(nameof(GetBytesSeeds))]
    [FuzzDictionary(nameof(BytesTokens))]
    internal static void Bytes(string text)
    {
        var expected = DecodeBytes(text);
        var success = ConvertUtilities.DefaultConverter.TryChangeType(text, typeof(byte[]), CultureInfo.InvariantCulture, out var value);
        FuzzAssert.True(success == expected is not null, $"The conversion to bytes returns {success}, and the decoders disagree");
        if (expected is null)
        {
            FuzzAssert.True(value is null, $"A failed conversion to bytes returns a value");
            return;
        }

        FuzzAssert.True(value is byte[] bytes && bytes.AsSpan().SequenceEqual(expected), $"The conversion to bytes and the decoders return different bytes");
    }

    private static byte[]? DecodeBytes(string text)
    {
        var isPrefixed = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!isPrefixed)
        {
            try
            {
                return Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                // Not base64, try hexadecimal
            }
        }

        try
        {
            return Convert.FromHexString(isPrefixed ? text[2..] : text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static CultureInfo CreateCustomCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ";";
        culture.NumberFormat.NumberGroupSeparator = "_";
        culture.NumberFormat.NegativeSign = "~";
        return culture;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNullableSeeds() => GetSeeds(Examples);

    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds() => GetSeeds(NumberExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetBytesSeeds() => GetSeeds(BytesExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string[] examples) => examples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));

    private sealed class TextValue(string text)
    {
        public override string ToString() => text;
    }
}
