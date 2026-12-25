using System.Buffers.Binary;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Runtime.CompilerServices;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.TypeConverterFuzz;

/// <summary>
/// Converting a value to <see cref="Nullable{T}"/> agrees with converting it to <c>T</c>: a blank text is <see langword="null"/>,
/// and any other value, a text or not, gives the same result, boxed as a <c>T</c>. Converting a text to a value accepts the
/// texts of the <see cref="TypeConverter"/> of the type, converting a text to bytes agrees with the decoders of <see cref="Convert"/>,
/// and converting a date keeps its instant. No conversion throws.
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

    [Flags]
    private enum SampleUInt64Flags : ulong
    {
        None = 0,
        First = 1,
        Last = 1UL << 63,
    }

    // System.Drawing.Point has a TypeConverter that returns null for an empty text
    private static readonly Type[] AllTypes = [.. ValueTypes, typeof(DateOnly), typeof(TimeOnly), typeof(Point), typeof(byte[]), typeof(string), typeof(CultureInfo), typeof(Uri), typeof(Version)];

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

    private static readonly CultureInfo[] CustomCultures = [CultureInfo.InvariantCulture, CreateCustomCulture()];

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

    private static readonly Type[] ParsedTypes =
    [
        typeof(bool), typeof(char), typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(DayOfWeek), typeof(SampleFlags), typeof(SampleUInt64Flags),
    ];

    private static readonly string[] ValueTokens = [.. Tokens, "\u00A0", "\0", "~", "First", "Last", "AM", "PM", "GMT", "January", "Sat", "0001-01-01", "9999-12-31T23:59:59"];

    private static readonly string[] ValueExamples =
    [
        .. Examples, "  ", " x ", "\u00A0x\u00A0", "\u00A0true\u00A0", "true\0", "trueish", "{00000000-0000-0000-0000-000000000001}", "(00000000-0000-0000-0000-000000000001)",
        "\u00A02020-01-02T03:04:05\u00A0", "01~02~2020", "0001-01-01", "9999-12-31T23:59:59", "\u00A01.02:03:04\u00A0", "99999999.00:00:00", "1,2", "Option1, 2", "Option1,", "Option1, abc",
        "First, 9223372036854775808", "Last,1", "99999999999999999999, 1",
    ];

    private static readonly CultureInfo[] DateCultures = [CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR")];

    private static readonly string[] BytesTokens =
    [
        "0x", "0X", "00", "0A", "1b", "FF", "G", "A", "AQ==", "AQI=", "AQID", "AQIDBA==", "=", "==", "+", "/", "-", "_", " ", "\t", "\r\n", "\u00A0",
    ];

    private static readonly string[] BytesExamples =
    [
        "", "   ", "AQ==", "AQ", "AQ ID BA==", "AQIDBA===", "AQIDBA==", "AQIDBA=", "0x", "0x0", "0xGG", "0X0a1b", "0x0A 1B", "0A1B2C", "0a1b", "ab cd", "not base64", "\u00E9",
        new('A', 256), new('A', 257), new('A', 258), new('A', 400), "0x" + new string('F', 600), new('F', 602),
    ];

    /// <summary>The conversions of the dates depend on the local time zone: use one that has an offset. TZ is only read on Unix.</summary>
    [ModuleInitializer]
    internal static void SetLocalTimeZone()
    {
        if (!OperatingSystem.IsWindows())
        {
            Environment.SetEnvironmentVariable("TZ", "America/New_York");
            TimeZoneInfo.ClearCachedData();
        }
    }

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

        AssertDoesNotThrow(text);

        var inputs = new List<object> { text.Length, unchecked((sbyte)text.Length) };
        if (text.Length > 0)
        {
            inputs.Add(text[0]);
        }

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
            FuzzAssert.True(ConvertUtilities.DefaultConverter.TryChangeType(doubleValue, provider, out bool boolValue) && boolValue == (doubleValue != 0), $"{doubleValue} is not converted to the right boolean");
        }

        foreach (var input in inputs)
        {
            for (var i = 0; i < ValueTypes.Length; i++)
            {
                AssertNullableAgrees(input, i, provider);
            }

            AssertDoesNotThrow(input);
        }
    }

    private static void AssertDoesNotThrow(object input)
    {
        foreach (var type in AllTypes)
        {
            var success = ConvertUtilities.DefaultConverter.TryChangeType(input, type, CultureInfo.InvariantCulture, out var value);
            FuzzAssert.True(value is null ? !success || !type.IsValueType : type.IsInstanceOfType(value), $"The conversion of a {input.GetType()} to {type} returns {success}, with a value that is not a {type}");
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
        AssertAcceptsTheTextsOfTheTypeConverter(text, NumberTypes);
    }

    /// <summary>The input is a text, converted to each type that is not a number and whose <see cref="TypeConverter"/> the converter skips when it would throw.</summary>
    [FuzzTarget("typeconverter-value")]
    [FuzzSeedSource(nameof(GetValueSeeds))]
    [FuzzDictionary(nameof(ValueTokens))]
    internal static void Value(string text)
    {
        AssertAcceptsTheTextsOfTheTypeConverter(text, ParsedTypes);
    }

    private static void AssertAcceptsTheTextsOfTheTypeConverter(string text, Type[] types)
    {
        foreach (var culture in CustomCultures)
        {
            foreach (var type in types)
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

                AssertAcceptedText(text, type, culture, expected);
                AssertAcceptedText(new TextValue(text), type, culture, expected);
            }
        }
    }

    private static void AssertAcceptedText(object input, Type type, CultureInfo culture, object? expected)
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

    /// <summary>
    /// The input is the ticks of a date and its kind or its offset. The conversions between <see cref="DateTime"/> and <see cref="DateTimeOffset"/>
    /// keep the instant, and the conversions to a string keep it to the second.
    /// </summary>
    [FuzzTarget("typeconverter-date")]
    [FuzzSeedSource(nameof(GetDateSeeds))]
    internal static void Date(byte kind, short offsetInMinutes, long ticks)
    {
        var dateTime = new DateTime((long)((ulong)ticks % ((ulong)DateTime.MaxValue.Ticks + 1)), (DateTimeKind)(kind % 3));
        var offset = TimeSpan.FromMinutes(offsetInMinutes % ((14 * 60) + 1));
        var utcTicks = dateTime.Ticks - offset.Ticks;
        var dateTimeOffset = utcTicks < 0 || utcTicks > DateTime.MaxValue.Ticks ? new DateTimeOffset(dateTime.Ticks, TimeSpan.Zero) : new DateTimeOffset(dateTime.Ticks, offset);
        var time = TimeOnly.FromDateTime(dateTime);
        foreach (var input in new object[] { dateTime, dateTimeOffset, time, DateOnly.FromDateTime(dateTime), dateTime.TimeOfDay })
        {
            AssertDoesNotThrow(input);
        }

        var converter = ConvertUtilities.DefaultConverter;
        if (converter.TryChangeType(dateTime, CultureInfo.InvariantCulture, out DateTimeOffset convertedDateTimeOffset))
        {
            var expectedOffset = dateTime.Kind is DateTimeKind.Utc ? TimeSpan.Zero : TimeZoneInfo.Local.GetUtcOffset(dateTime);
            FuzzAssert.True(convertedDateTimeOffset.Ticks == dateTime.Ticks && convertedDateTimeOffset.Offset == expectedOffset, $"The DateTimeOffset of {dateTime:O} is another instant: {convertedDateTimeOffset:O}");
        }
        else
        {
            // Only the instants of the first and the last day can be out of range
            FuzzAssert.True(dateTime.Kind is not DateTimeKind.Utc, $"{dateTime:O} is not converted to a DateTimeOffset");
            FuzzAssert.True(dateTime.Ticks < TimeSpan.TicksPerDay || dateTime.Ticks > DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay, $"{dateTime:O} is not converted to a DateTimeOffset");
        }

        FuzzAssert.True(converter.TryChangeType(dateTimeOffset, CultureInfo.InvariantCulture, out DateTime convertedDateTime), $"{dateTimeOffset:O} is not converted to a DateTime");
        FuzzAssert.True(convertedDateTime == dateTimeOffset.LocalDateTime && convertedDateTime.Kind is DateTimeKind.Local, $"The DateTime of {dateTimeOffset:O} is another instant: {convertedDateTime:O}");

        FuzzAssert.True(converter.TryChangeType(time, CultureInfo.InvariantCulture, out TimeSpan timeSpan) && timeSpan == time.ToTimeSpan(), $"The TimeSpan of {time:O} is {timeSpan}");

        foreach (var culture in DateCultures)
        {
            FuzzAssert.True(converter.TryChangeType(dateTime, culture, out string? text), $"{dateTime:O} is not converted to a string");
            FuzzAssert.True(converter.TryChangeType(text, culture, out DateTime parsedDateTime) && parsedDateTime.Ticks == TruncateToSecond(dateTime.Ticks), $"'{text}', the text of {dateTime:O}, is converted to {parsedDateTime:O}");

            FuzzAssert.True(converter.TryChangeType(dateTimeOffset, culture, out text), $"{dateTimeOffset:O} is not converted to a string");
            FuzzAssert.True(converter.TryChangeType(text, culture, out DateTimeOffset parsedDateTimeOffset) && parsedDateTimeOffset.UtcTicks == TruncateToSecond(dateTimeOffset.UtcTicks), $"'{text}', the text of {dateTimeOffset:O}, is converted to {parsedDateTimeOffset:O}");

            FuzzAssert.True(converter.TryChangeType(time, culture, out text), $"{time:O} is not converted to a string");
            FuzzAssert.True(converter.TryChangeType(text, culture, out TimeOnly parsedTime) && parsedTime.Ticks == TruncateToSecond(time.Ticks), $"'{text}', the text of {time:O}, is converted to {parsedTime:O}");
        }

        static long TruncateToSecond(long ticks) => ticks - (ticks % TimeSpan.TicksPerSecond);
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
        culture.DateTimeFormat.DateSeparator = "~";
        return culture;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNullableSeeds() => GetSeeds(Examples);

    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds() => GetSeeds(NumberExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetValueSeeds() => GetSeeds(ValueExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetDateSeeds()
    {
        DateTime[] dates =
        [
            DateTime.MinValue, DateTime.MinValue.AddHours(3), DateTime.MaxValue, new(2020, 7, 2), new(2020, 7, 2, 3, 4, 5, 678), new(2020, 1, 2, 23, 59, 59), new(1850, 1, 2, 3, 4, 5),
            new(2020, 3, 8, 2, 30, 0), new(2020, 11, 1, 1, 30, 0),
        ];

        foreach (var date in dates)
        {
            for (byte kind = 0; kind < 3; kind++)
            {
                foreach (var offset in new short[] { 0, -300, 540 })
                {
                    var data = new byte[sizeof(byte) + sizeof(short) + sizeof(long)];
                    data[0] = kind;
                    BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(1), offset);
                    BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(3), date.Ticks);
                    yield return ($"{date:O} {(DateTimeKind)kind} {offset}", data);
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBytesSeeds() => GetSeeds(BytesExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string[] examples) => examples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));

    private sealed class TextValue(string text)
    {
        public override string ToString() => text;
    }
}
