using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.TypeConverterFuzz;

/// <summary>
/// Converting a value to <see cref="Nullable{T}"/> agrees with converting it to <c>T</c>: a blank text is <see langword="null"/>,
/// and any other value, a text or not, gives the same result, boxed as a <c>T</c>.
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

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("typeconverter-nullable", Nullable) { Seeds = GetSeeds, Dictionary = Tokens },
    ];

    /// <summary>
    /// The input is a text, converted to each value type and to its nullable type. Its length, and the numbers it
    /// represents, are converted too, as values that are not texts.
    /// </summary>
    private static void Nullable(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data);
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

    private static IEnumerable<FuzzSeed> GetSeeds() => Examples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));
}
