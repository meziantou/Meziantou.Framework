using System.Buffers.Binary;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.FastEnumGenerator.FuzzEnums;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.FastEnumGenerator.Fuzz;

/// <summary>
/// The intercepted <c>Enum.Parse&lt;TEnum&gt;</c> and <c>Enum.TryParse&lt;TEnum&gt;</c> calls, and the generated
/// <c>TEnum.Parse</c> and <c>TEnum.TryParse</c> members, agree with the reflection-based <see cref="Enum.Parse(Type, string, bool)"/>
/// and <see cref="Enum.TryParse(Type, string?, bool, out object?)"/>, which are not intercepted: same result, and for the
/// intercepted calls the same exception. A parsed value formats back to a text that parses to the same value, also with the
/// names of the attributes.
/// </summary>
public static partial class FastEnumGeneratorFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "Red", "red", "RED", "Green", "Blue", "Purple", "Zero", "Alias", "None", "Read", "Write", "Execute", "ReadWrite", "All", "read access",
        "Delete", "Share", "Yes, please", "yes, PLEASE", " Yes, please ", "Yes", "please", " padded ", " PADDED ", "padded", "read access, Yes, please", "Write,  padded ",
        "Min", "Mid", "Max", ",", ", ", " ", "\t", "\n", "\u00A0", "\u2028", "+", "-", "0", "1", "2", "3", "7", "8", "255", "256", "-3",
        "9223372036854775808", "18446744073709551615", "18446744073709551616", "\u0660", "\uFF11", "\u0130", "\u212A",
    ];

    /// <summary>
    /// The first byte selects the enum and <c>ignoreCase</c>, the rest is the text to parse.
    /// </summary>
    [FuzzTarget("fast-enum-parse")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte options, string text)
    {
        var ignoreCase = (options & 0x80) != 0;
        switch ((options & 0x7F) % 3)
        {
            case 0:
                CheckColor(text, ignoreCase);
                break;
            case 1:
                CheckPermission(text, ignoreCase);
                break;
            default:
                CheckLarge(text, ignoreCase);
                break;
        }
    }

    /// <summary>
    /// The first byte selects the enum, the rest is the value. The intercepted calls and the generated members give the
    /// name of the reflection-based <see cref="Enum"/> methods, which are called on a boxed value and are not intercepted.
    /// </summary>
    [FuzzTarget("fast-enum-format")]
    [FuzzSeedSource(nameof(GetFormatSeeds))]
    internal static void Format(byte options, ulong value, ulong flag)
    {
        switch (options % 4)
        {
            case 0:
                CheckFormat(value, flag, FuzzEnumFormatters.Color);
                break;
            case 1:
                CheckFormat(value, flag, FuzzEnumFormatters.Permission);
                break;
            case 2:
                CheckFormat(value, flag, FuzzEnumFormatters.Large);
                break;
            default:
                CheckFormat(value, flag, FuzzEnumFormatters.Access);
                break;
        }
    }

    private static void CheckFormat<T>(ulong number, ulong flagNumber, EnumFormatters<T> formatters)
        where T : struct, Enum
    {
        var boxed = (Enum)Enum.ToObject(typeof(T), number);
        var value = (T)boxed;
        var name = typeof(T).Name;

        var expected = boxed.ToString();
        FuzzAssert.Equal(expected, formatters.InterceptedToString(value), $"The intercepted ToString differs from Enum.ToString for {name} {number}");
        FuzzAssert.Equal(expected, formatters.ToStringFast(value), $"ToStringFast differs from Enum.ToString for {name} {number}");
        var metadata = formatters.ToStringFastWithMetadata(value);
        var names = expected.Split(", ");
        FuzzAssert.Equal(string.Join(", ", names.Select(Metadata<T>.GetName)), metadata, $"ToStringFast(useMetadata: true) does not write the names of Enum.ToString for {name} {number}");

        // The text reads back, except a list that holds a name with a comma or surrounding white space: a list is split on
        // the commas, and its names are trimmed
        var canReadBack = names.Length == 1 || names.Select(Metadata<T>.GetName).All(static name => !name.Contains(',', StringComparison.Ordinal) && name.Trim().Length == name.Length);
        FuzzAssert.Equal(canReadBack, formatters.TryParseWithMetadata(metadata, false, out var readBack), $"TryParse(useMetadata: true) disagrees on {FuzzAssert.Format(metadata)}, the text of {name} {number}");
        FuzzAssert.Equal(canReadBack ? value : default, readBack, $"{FuzzAssert.Format(metadata)} does not parse back to {name} {number} with useMetadata");

        var expectedName = Enum.GetName(typeof(T), boxed);
        FuzzAssert.Equal(expectedName, formatters.InterceptedGetName(value), $"The intercepted GetName differs from Enum.GetName for {name} {number}");
        FuzzAssert.Equal(expectedName, formatters.GetName(value), $"GetName differs from Enum.GetName for {name} {number}");

        var expectedIsDefined = Enum.IsDefined(typeof(T), boxed);
        FuzzAssert.Equal(expectedIsDefined, formatters.InterceptedIsDefined(value), $"The intercepted IsDefined differs from Enum.IsDefined for {name} {number}");
        FuzzAssert.Equal(expectedIsDefined, formatters.IsDefinedFast(value), $"IsDefinedFast differs from Enum.IsDefined for {name} {number}");

        var flag = (Enum)Enum.ToObject(typeof(T), flagNumber);
        FuzzAssert.Equal(boxed.HasFlag(flag), formatters.HasFlagFast(value, (T)flag), $"HasFlagFast differs from Enum.HasFlag for {name} {number} and {flagNumber}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormatSeeds()
    {
        // The values of the enums, their combinations and their neighbors
        ulong[] values = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 0x10, 0x11, 0x18, 0x1F, 0x100, 0x103, 0x107, 0x8000, 0x8103, unchecked((ulong)-3), unchecked((ulong)-32768), 1UL << 63, ulong.MaxValue - 1, ulong.MaxValue];
        for (byte options = 0; options < 4; options++)
        {
            foreach (var value in values)
            {
                var data = new byte[17];
                data[0] = options;
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(1), value);
                BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(9), 1);
                yield return (string.Create(CultureInfo.InvariantCulture, $"format-{options}-{value:X}"), data);
            }
        }
    }

    private static void CheckColor(string text, bool ignoreCase) => Check(text, ignoreCase, FuzzEnumParsers.Color);

    private static void CheckPermission(string text, bool ignoreCase) => Check(text, ignoreCase, FuzzEnumParsers.Permission);

    private static void CheckLarge(string text, bool ignoreCase) => Check(text, ignoreCase, FuzzEnumParsers.Large);

    private static void Check<T>(string text, bool ignoreCase, EnumParsers<T> parsers)
        where T : struct, Enum
    {
        var expectedSucceeded = Enum.TryParse(typeof(T), text, ignoreCase, out var boxed);
        var expected = expectedSucceeded ? (T)boxed! : default;
        var expectedException = GetParseException(() => _ = Enum.Parse(typeof(T), text, ignoreCase));
        FuzzAssert.Equal(expectedSucceeded, expectedException is null, $"Enum.Parse and Enum.TryParse disagree on {FuzzAssert.Format(text)}");

        foreach (var parse in ignoreCase ? parsers.Intercepted : [.. parsers.Intercepted, .. parsers.InterceptedCaseSensitive])
        {
            var actual = default(T);
            var exception = GetParseException(() => actual = parse(text, ignoreCase));
            FuzzAssert.Equal(expectedException?.GetType(), exception?.GetType(), $"The intercepted Enum.Parse<{typeof(T).Name}> throws another exception for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(expectedException?.Message, exception?.Message, $"The intercepted Enum.Parse<{typeof(T).Name}> throws another message for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(expected, actual, $"The intercepted Enum.Parse<{typeof(T).Name}> returns another value for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
        }

        foreach (var tryParse in ignoreCase ? parsers.InterceptedTry : [.. parsers.InterceptedTry, .. parsers.InterceptedTryCaseSensitive])
        {
            var succeeded = tryParse(text, ignoreCase, out var actual);
            FuzzAssert.Equal(expectedSucceeded, succeeded, $"The intercepted Enum.TryParse<{typeof(T).Name}> disagrees on {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(expected, actual, $"The intercepted Enum.TryParse<{typeof(T).Name}> returns another value for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
        }

        // The generated members throw the same exception types, with their own message.
        foreach (var parse in parsers.Generated)
        {
            var actual = default(T);
            var exception = GetParseException(() => actual = parse(text, ignoreCase));
            FuzzAssert.Equal(expectedException?.GetType(), exception?.GetType(), $"{typeof(T).Name}.Parse throws another exception for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(expected, actual, $"{typeof(T).Name}.Parse returns another value for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
        }

        foreach (var tryParse in parsers.GeneratedTry)
        {
            var succeeded = tryParse(text, ignoreCase, out var actual);
            FuzzAssert.Equal(expectedSucceeded, succeeded, $"{typeof(T).Name}.TryParse disagrees on {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(expected, actual, $"{typeof(T).Name}.TryParse returns another value for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase})");
        }

        CheckMetadata(text, ignoreCase, parsers, expectedSucceeded, expected);

        if (!expectedSucceeded)
            return;

        // The intercepted ToString formats like Enum.ToString, and its text parses back to the same value.
        var formatted = parsers.Format(expected);
        FuzzAssert.Equal(((Enum)boxed!).ToString(), formatted, $"The intercepted ToString differs from Enum.ToString for {FuzzAssert.Format(text)}");
        FuzzAssert.True(parsers.InterceptedTry[0](formatted, false, out var roundTripped), $"{FuzzAssert.Format(formatted)}, the text of a parsed value, does not parse");
        FuzzAssert.Equal(expected, roundTripped, $"{FuzzAssert.Format(formatted)} does not parse back to the value it was formatted from");
    }

    private static void CheckMetadata<T>(string text, bool ignoreCase, EnumParsers<T> parsers, bool succeededWithoutMetadata, T valueWithoutMetadata)
        where T : struct, Enum
    {
        var expectedSucceeded = parsers.GeneratedTryWithMetadata[0](text, ignoreCase, out var expected);
        foreach (var tryParse in parsers.GeneratedTryWithMetadata)
        {
            FuzzAssert.Equal(expectedSucceeded, tryParse(text, ignoreCase, out var actual), $"The overloads of {typeof(T).Name}.TryParse disagree on {FuzzAssert.Format(text)} with useMetadata (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(expected, actual, $"The overloads of {typeof(T).Name}.TryParse return other values for {FuzzAssert.Format(text)} with useMetadata (ignoreCase: {ignoreCase})");
        }

        foreach (var parse in parsers.GeneratedWithMetadata)
        {
            var actual = default(T);
            var exception = GetParseException(() => actual = parse(text, ignoreCase));
            FuzzAssert.Equal(expectedSucceeded, exception is null, $"{typeof(T).Name}.Parse and TryParse disagree on {FuzzAssert.Format(text)} with useMetadata (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(expected, actual, $"{typeof(T).Name}.Parse and TryParse return other values for {FuzzAssert.Format(text)} with useMetadata (ignoreCase: {ignoreCase})");
        }

        if (!Metadata<T>.HasNames)
        {
            FuzzAssert.Equal(succeededWithoutMetadata, expectedSucceeded, $"useMetadata changes the result of {typeof(T).Name}.TryParse for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase}), without metadata on the enum");
            FuzzAssert.Equal(valueWithoutMetadata, expected, $"useMetadata changes the value of {typeof(T).Name}.TryParse for {FuzzAssert.Format(text)} (ignoreCase: {ignoreCase}), without metadata on the enum");
            return;
        }

        // The whole text is the name of a member, whatever its characters
        foreach (var (name, value) in Metadata<T>.Members)
        {
            if (!string.Equals(name, text, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                continue;

            FuzzAssert.True(expectedSucceeded, $"{FuzzAssert.Format(text)}, the name of a member of {typeof(T).Name}, does not parse with useMetadata (ignoreCase: {ignoreCase})");
            FuzzAssert.Equal(value, expected, $"{FuzzAssert.Format(text)} does not parse to the member of {typeof(T).Name} that has this name (ignoreCase: {ignoreCase})");
        }

        if (expectedSucceeded && Enum.IsDefined(typeof(T), expected))
        {
            var formatted = parsers.FormatWithMetadata(expected);
            FuzzAssert.True(parsers.GeneratedTryWithMetadata[0](formatted, false, out var roundTripped), $"{FuzzAssert.Format(formatted)}, the text of a parsed value, does not parse with useMetadata");
            FuzzAssert.Equal(expected, roundTripped, $"{FuzzAssert.Format(formatted)} does not parse back to the value it was formatted from with useMetadata");
        }
    }

    private static Exception? GetParseException(Action parse)
    {
        try
        {
            parse();
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            return exception;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var index = 0;
        foreach (var text in Tokens.Concat(GetTestStrings()).Distinct(StringComparer.Ordinal))
        {
            // Every enum, with and without ignoreCase
            foreach (var options in (byte[])[0x00, 0x01, 0x02, 0x80, 0x81, 0x82])
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"parse-{index++:D4}"), [options], text);
            }
        }
    }

    private static IEnumerable<string> GetTestStrings()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in (string[])["FastEnumGeneratedBehaviorTests.cs", "FastEnumInterceptorTests.cs"])
        {
            var source = FuzzResources.ReadText(typeof(FastEnumGeneratorFuzzTargets).Assembly, name);
            foreach (Match match in StringLiteralRegex().Matches(source))
            {
                var value = Unescape(match.Groups["value"].Value);
                if (result.Add(value))
                    yield return value;
            }
        }
    }

    private static string Unescape(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                result.Append(value[i]);
                continue;
            }

            i++;
            switch (value[i])
            {
                case 'n':
                    result.Append('\n');
                    break;
                case 'r':
                    result.Append('\r');
                    break;
                case 't':
                    result.Append('\t');
                    break;
                case '0':
                    result.Append('\0');
                    break;
                case 'u' when i + 4 < value.Length:
                    result.Append((char)int.Parse(value.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default:
                    result.Append(value[i]);
                    break;
            }
        }

        return result.ToString();
    }

    /// <summary>The names that the attributes give to the members, read with reflection.</summary>
    private static class Metadata<T>
        where T : struct, Enum
    {
        private static readonly Dictionary<string, string> Names = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(static field => field.IsDefined(typeof(DisplayAttribute)))
            .ToDictionary(static field => field.Name, static field => field.GetCustomAttribute<DisplayAttribute>()!.Name!, StringComparer.Ordinal);

        public static (string Name, T Value)[] Members { get; } = [.. typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static).Select(static field => (GetName(field.Name), (T)field.GetValue(obj: null)!))];

        public static bool HasNames => Names.Count > 0;

        public static string GetName(string name) => Names.GetValueOrDefault(name, name);
    }

    [GeneratedRegex(@"(?<![@$])""(?<value>(?:[^""\\\r\n]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();
}
