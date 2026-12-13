using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.ByteSizeFuzz;

/// <summary>
/// The string, UTF-16 and UTF-8 parsers of <see cref="ByteSize"/> agree, and compute the number of bytes a reference
/// implementation using <see cref="BigInteger"/> computes. The formatters agree, and the text they write in any unit parses
/// back to the same size.
/// </summary>
public static partial class ByteSizeFuzzTargets
{
    // The reference implementation computes powers of ten
    private const int MaxReferenceExponent = 500;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly NumberFormatInfo CustomNumberFormat = new() { NumberDecimalSeparator = ",", NegativeSign = "~", PositiveSign = "#" };

    private static readonly IFormatProvider[] Providers = [CultureInfo.InvariantCulture, CustomNumberFormat];

    private static readonly (string Name, long Factor)[] Units =
    [
        ("B", 1L), ("kB", 1_000L), ("MB", 1_000_000L), ("GB", 1_000_000_000L), ("TB", 1_000_000_000_000L), ("PB", 1_000_000_000_000_000L), ("EB", 1_000_000_000_000_000_000L),
        ("kiB", 1L << 10), ("MiB", 1L << 20), ("GiB", 1L << 30), ("TiB", 1L << 40), ("PiB", 1L << 50), ("EiB", 1L << 60),
    ];

    private static readonly string[] Formats = ["G", "Gi", "", "F", "Fi", .. Units.Select(unit => unit.Name)];

    // The number of decimals is limited, so the text does not always parse back to the same size. "MB200" does not fit in the
    // buffer ToString uses.
    private static readonly string[] PrecisionFormats = ["G2", "Gi3", "B0", "kB1", "MiB010", "EB20", "MB55", "MB200"];

    private static readonly string[] Tokens =
    [
        "0", "1", "9", ".", ",", "-", "+", "~", "#", "e", "E", "e-", "e+", "NaN", "Infinity", " ", "\t", "\v", "\f", "\r\n", "\0", "0.000249", "9223372036854775807", "9223372036854775808",
        .. Units.Select(unit => unit.Name), "b", "i", .. new[] { 0x85, 0xA0, 0x2028, 0x3000 }.Select(c => ((char)c).ToString()),
    ];

    private static readonly string[] ParseExamples =
    [
        "", "B", "iB", "1", "1b", "1 B", "1 KB", "1 kiB", "1.5 kB", "1PB", "1EB", "1 EiB", "1Bk", "1AB", "ten MB", "100EB", "0.000249MB", "-0.000249999MB", "2.49e-4MB", "249e-6MB", ".5kB", "5.kB", "+1.5kB",
        "1,5MB", "~1,5MB", "2,49e~4MB", "1,5e#3B", "0e99999999999B", "1e-99999999999EB", "1e99999999999B", "1.0000009536743164MiB", "7.9999999999999999992EiB", "8.0EiB", "9.223372036854775807EB",
        "9.223372036854775808EB", "-9.223372036854775808EB", "9223372036854775807.5B", "NaN", "Infinity", "-Infinity", "\t\v\f\r\n1MB ", (char)0xA0 + "1MB" + (char)0x3000, "1.5\0",
    ];

    private static readonly long[] FormatExamples = [0, 1, -1, 32, 249, 1_000, 1_024, 1_510_000, 9_007_199_254_740_991, 9_007_199_254_740_992, 9_007_199_254_740_993, 999_999_999_999_999, 1_000_000_000_000_001, 1L << 60, long.MaxValue, long.MinValue, long.MaxValue - 1];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("bytesize-parse", Parse) { Seeds = GetParseSeeds, Dictionary = Tokens },
        new("bytesize-format", Format) { Seeds = GetFormatSeeds },
    ];

    /// <summary>The input is a text. The parsers agree for each provider, and with the reference implementation for the invariant culture.</summary>
    private static void Parse(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data);
        byte[]? utf8;
        try
        {
            utf8 = StrictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            utf8 = null;
        }

        foreach (var provider in Providers)
        {
            var success = ByteSize.TryParse(text, provider, out var value);
            FuzzAssert.Equal(success, ByteSize.TryParse(text.AsSpan(), provider, out var spanValue), "The string and span parsers disagree");
            FuzzAssert.Equal(value, spanValue, "The string and span parsers return different values");

            try
            {
                FuzzAssert.Equal(value, ByteSize.Parse(text, provider), "Parse and TryParse return different values");
                FuzzAssert.True(success, "Parse accepts a text that TryParse rejects");
            }
            catch (FormatException)
            {
                FuzzAssert.False(success, "Parse rejects a text that TryParse accepts");
            }

            if (utf8 is not null)
            {
                FuzzAssert.Equal(success, TryParseUtf8<ByteSize>(utf8, provider, out var utf8Value), "The UTF-16 and UTF-8 parsers disagree");
                FuzzAssert.Equal(value, utf8Value, "The UTF-16 and UTF-8 parsers return different values");
            }
            else
            {
                FuzzAssert.False(success, "A text with an unpaired surrogate was accepted");
            }
        }

        // The raw input can be invalid UTF-8: the parser must not throw, and agrees with the generic interface
        var rawSuccess = ByteSize.TryParse(data, out var rawValue);
        FuzzAssert.Equal(rawSuccess, TryParseUtf8<ByteSize>(data, CultureInfo.InvariantCulture, out var rawGenericValue), "The UTF-8 parsers disagree");
        FuzzAssert.Equal(rawValue, rawGenericValue, "The UTF-8 parsers return different values");

        CheckReference(text);
    }

    private static void CheckReference(string text)
    {
        var match = SizeRegex().Match(text);
        if (!match.Success)
            return;

        var exponentText = match.Groups["exponent"].Value;
        if (exponentText.Length > 5)
            return;

        var exponent = exponentText.Length is 0 ? 0 : int.Parse(exponentText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var fraction = match.Groups["fraction"].Value;
        var digits = match.Groups["integer"].Value + fraction;
        if (digits.Length is 0 or > MaxReferenceExponent || Math.Abs(exponent) > MaxReferenceExponent)
            return;

        var unitName = match.Groups["unit"].Value;
        var factor = unitName.Length is 0 ? 1L : Units.Single(unit => string.Equals(unit.Name, unitName, StringComparison.OrdinalIgnoreCase)).Factor;

        var power = exponent - fraction.Length;
        var numerator = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture) * factor * BigInteger.Pow(10, Math.Max(power, 0));
        var expected = BigInteger.Divide(numerator, BigInteger.Pow(10, Math.Max(-power, 0)));

        var isNegative = match.Groups["sign"].Value is "-";
        var isExpectedValid = expected <= long.MaxValue || (isNegative && expected == -(BigInteger)long.MinValue);
        var success = ByteSize.TryParse(text, CultureInfo.InvariantCulture, out var value);
        if (!isExpectedValid && digits.Length + Math.Abs(exponent) > 300)
        {
            FuzzAssert.False(success, "A size that does not fit in a long was accepted");
            return;
        }

        FuzzAssert.Equal(isExpectedValid, success, "The parser and the reference implementation disagree");
        if (!success)
            return;

        var actual = BigInteger.Abs(value.Value);
        FuzzAssert.True(value.Value is 0 || (value.Value < 0) == isNegative, "The sign is not valid");

        // A binary unit is read as a double below 2^53 bytes, so the size can be rounded up to the next byte
        var difference = actual - expected;
        var isRounded = factor > 1 && long.IsPow2(factor) && actual < (1L << 53) && difference.IsOne;
        FuzzAssert.True(difference.IsZero || isRounded, $"The value is not exact. Expected: {expected.ToString(CultureInfo.InvariantCulture)}, actual: {actual.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>The input is a number of bytes. The formatters agree for each format, and the text parses back to the same size.</summary>
    private static void Format(ReadOnlySpan<byte> data)
    {
        Span<byte> valueBytes = stackalloc byte[sizeof(long)];
        valueBytes.Clear();
        data[..Math.Min(data.Length, sizeof(long))].CopyTo(valueBytes);
        var size = new ByteSize(BinaryPrimitives.ReadInt64LittleEndian(valueBytes));

        Span<char> chars = stackalloc char[256];
        Span<byte> bytes = stackalloc byte[256];
        foreach (var provider in Providers)
        {
            foreach (var format in Formats)
            {
                var text = size.ToString(format, provider);
                FuzzAssert.True(ByteSize.TryParse(text, provider, out var parsed), "The formatted text is not valid");
                FuzzAssert.Equal(size, parsed, "The formatted text does not round-trip");

                FuzzAssert.True(size.TryFormat(chars, out var charsWritten, format, provider), "TryFormat failed");
                FuzzAssert.Equal(text, chars[..charsWritten].ToString(), "ToString and TryFormat write different texts");

                FuzzAssert.True(size.TryFormat(bytes, out var bytesWritten, format, provider), "TryFormat failed");
                FuzzAssert.Equal(text, Encoding.UTF8.GetString(bytes[..bytesWritten]), "ToString and the UTF-8 TryFormat write different texts");
                FuzzAssert.True(TryParseUtf8<ByteSize>(bytes[..bytesWritten], provider, out var utf8Parsed), "The formatted UTF-8 text is not valid");
                FuzzAssert.Equal(size, utf8Parsed, "The formatted UTF-8 text does not round-trip");

                FuzzAssert.False(size.TryFormat(chars[..(charsWritten - 1)], out _, format, provider), "TryFormat succeeded with a buffer that is too small");
                FuzzAssert.False(size.TryFormat(bytes[..(bytesWritten - 1)], out _, format, provider), "The UTF-8 TryFormat succeeded with a buffer that is too small");
            }

            foreach (var format in PrecisionFormats)
            {
                var text = size.ToString(format, provider);

                FuzzAssert.True(size.TryFormat(chars, out var charsWritten, format, provider), "TryFormat failed");
                FuzzAssert.Equal(text, chars[..charsWritten].ToString(), "ToString and TryFormat write different texts");

                FuzzAssert.True(size.TryFormat(bytes, out var bytesWritten, format, provider), "TryFormat failed");
                FuzzAssert.Equal(text, Encoding.UTF8.GetString(bytes[..bytesWritten]), "ToString and the UTF-8 TryFormat write different texts");
            }
        }
    }

    private static bool TryParseUtf8<T>(ReadOnlySpan<byte> text, IFormatProvider provider, out T? value)
        where T : IUtf8SpanParsable<T>
    {
        return T.TryParse(text, provider, out value);
    }

    private static IEnumerable<FuzzSeed> GetParseSeeds() => ParseExamples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));

    private static IEnumerable<FuzzSeed> GetFormatSeeds()
    {
        foreach (var value in FormatExamples)
        {
            var data = new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(data, value);
            yield return new FuzzSeed("value-" + value.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    [GeneratedRegex(@"\A(?<sign>[+-]?)(?<integer>[0-9]*)(\.(?<fraction>[0-9]*))?(e(?<exponent>[+-]?[0-9]+))?(?<unit>([kmgtpe]i?)?b)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex SizeRegex();
}
