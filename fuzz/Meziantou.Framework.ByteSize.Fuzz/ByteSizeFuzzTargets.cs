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
/// back to the same size. A size created from a floating-point number is the size its text parses to, and a size
/// created from a <see cref="decimal"/> or a <see cref="ulong"/> is the exact product.
/// </summary>
public static partial class ByteSizeFuzzTargets
{
    // The reference implementation computes powers of ten
    private const int MaxReferenceExponent = 500;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly NumberFormatInfo CustomNumberFormat = new() { NumberDecimalSeparator = ",", NegativeSign = "~", PositiveSign = "#" };

    private static readonly NumberFormatInfo DigitSignNumberFormat = new() { PositiveSign = "p1", NegativeSign = "m2" };

    // .NET accepts a hyphen instead of the negative sign, white spaces after the sign, and a space instead of the decimal separator
    private static readonly NumberFormatInfo LenientNumberFormat = new() { NumberDecimalSeparator = ((char)0xA0).ToString(), NegativeSign = ((char)0x2212).ToString(), NumberNegativePattern = 2 };

    private static readonly IFormatProvider[] Providers = [CultureInfo.InvariantCulture, CustomNumberFormat, DigitSignNumberFormat, LenientNumberFormat];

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
        "0", "1", "9", ".", ",", "-", "+", "~", "#", "e", "E", "e-", "e+", "p1", "m2", "ep1", "em2", "NaN", "Infinity", " ", "\t", "\v", "\f", "\r\n", "\0", "0.000249", "9223372036854775807", "9223372036854775808",
        .. Units.Select(unit => unit.Name), "b", "i", .. new[] { 0x85, 0xA0, 0x2028, 0x202F, 0x2212, 0x3000 }.Select(c => ((char)c).ToString()),
    ];

    private static readonly string[] ParseExamples =
    [
        "", "B", "iB", "1", "1b", "1 B", "1 KB", "1 kiB", "1.5 kB", "1PB", "1EB", "1 EiB", "1Bk", "1AB", "ten MB", "100EB", "0.000249MB", "-0.000249999MB", "2.49e-4MB", "249e-6MB", ".5kB", "5.kB", "+1.5kB",
        "1,5MB", "~1,5MB", "2,49e~4MB", "1,5e#3B", "0e99999999999B", "1e-99999999999EB", "1e99999999999B", "1.0000009536743164MiB", "7.9999999999999999992EiB", "8.0EiB", "9.223372036854775807EB",
        "9.223372036854775808EB", "-9.223372036854775808EB", "9223372036854775807.5B", "NaN", "Infinity", "-Infinity", "p11.5kB", "m21.5kB", "p1.5kB", "1em23kB", "1ep13B", "m21.5ep13kB", "m21.5kiB", "1 5kB", "- 1 5kB", "15e-1kB", (char)0x2212 + "1" + (char)0xA0 + "5e" + (char)0x2212 + "1kB", "\t\v\f\r\n1MB ", (char)0xA0 + "1MB" + (char)0x3000, "1.5\0",
    ];

    private static readonly string[] FormatStringExamples =
    [
        .. Formats, .. PrecisionFormats, "KO", "ZZZ", "2", "g2", "fi3", "KIB1", "i", "ib", "xMB", "MBx", "MB2x", "MB-1", "MB 2", "MB2 ", " MB", "MB2147483648", "MB1000000000", "B1000000000",
    ];

    private static readonly double[] FromExamples =
    [
        0, -0.0, 1, 1.5, 1.9, 1.001, 2.01, -2.01, 2.0099999999999993, 0.0009, 1e15, 9.007199254740993, 9.1, 9.3, 9_007_199_254_740_994, 1L << 27, 1L << 60, 1e30, double.Epsilon, double.MaxValue, double.NaN, double.PositiveInfinity,
    ];

    private static readonly decimal[] FromDecimalExamples =
    [
        0, 1, 1.5m, 1.9m, 2.01m, -2.01m, 1.0019m, 8, -8, 9.223372036854775807m, 9.223372036854775808m, -9.223372036854775808m, 9_223_372_036_854_775_807.9m, 0.0000000000000000000000000001m,
        1.0000000000000000000000000000m, 6.9999999999999999999999999999m, -6.9999999999999999999999999999m, 7.999999999999999999999999999m, 0.0039062500000407859510054287m, decimal.MaxValue, decimal.MinValue,
    ];

    private static readonly ulong[] FromUInt64Examples = [0, 1, 16_777_217, 9_007_199_254_740_993, long.MaxValue, (ulong)long.MaxValue + 1, ulong.MaxValue];

    private static readonly long[] FormatExamples = [0, 1, -1, 32, 249, 1_000, 1_024, 1_510_000, 9_007_199_254_740_991, 9_007_199_254_740_992, 9_007_199_254_740_993, 999_999_999_999_999, 1_000_000_000_000_001, 1L << 60, long.MaxValue, long.MinValue, long.MaxValue - 1];

    /// <summary>The input is a text. The parsers agree for each provider and read the same number as <see cref="double"/>, and they agree with the reference implementation for the invariant culture.</summary>
    [FuzzTarget("bytesize-parse")]
    [FuzzSeedSource(nameof(GetParseSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(ReadOnlySpan<byte> data)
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

            CheckDouble(text, provider, success, value);
        }

        // The raw input can be invalid UTF-8: the parser must not throw, and agrees with the generic interface
        var rawSuccess = ByteSize.TryParse(data, out var rawValue);
        FuzzAssert.Equal(rawSuccess, TryParseUtf8<ByteSize>(data, CultureInfo.InvariantCulture, out var rawGenericValue), "The UTF-8 parsers disagree");
        FuzzAssert.Equal(rawValue, rawGenericValue, "The UTF-8 parsers return different values");

        CheckReference(text);
    }

    // The number of a size is the one double.TryParse reads with the same provider, apart from the rounding of the double
    private static void CheckDouble(string text, IFormatProvider provider, bool success, ByteSize value)
    {
        const double MaxValue = 9.2e18;
        const double MinOverflow = 9.3e18;

        var number = text.AsSpan().Trim();
        var unitLength = 0;
        var factor = 1L;
        foreach (var unit in Units)
        {
            if (unit.Name.Length > unitLength && number.EndsWith(unit.Name, StringComparison.OrdinalIgnoreCase))
            {
                unitLength = unit.Name.Length;
                factor = unit.Factor;
            }
        }

        if (!double.TryParse(number[..^unitLength], NumberStyles.Float, provider, out var parsed))
        {
            FuzzAssert.False(success, "A size whose number is not valid was accepted");
            return;
        }

        var expected = parsed * factor;
        if (!(Math.Abs(expected) < MinOverflow))
        {
            FuzzAssert.False(success, "A size that does not fit in a long was accepted");
        }
        else if (Math.Abs(expected) < MaxValue)
        {
            FuzzAssert.True(success, "A valid size was rejected");
            FuzzAssert.True(Math.Abs(value.Value - expected) <= 1 + (Math.Abs(expected) * 1e-14), "The value is not the number that double.TryParse reads");
        }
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
    [FuzzTarget("bytesize-format")]
    [FuzzSeedSource(nameof(GetFormatSeeds))]
    internal static void Format(ReadOnlySpan<byte> data)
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

    /// <summary>The input is a number of bytes followed by a format. <c>ToString</c> and <c>TryFormat</c> accept the same formats, whatever the size of the destination.</summary>
    [FuzzTarget("bytesize-format-string")]
    [FuzzSeedSource(nameof(GetFormatStringSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void FormatString(long value, string format)
    {
        // The length of the text is the precision, so a large one only measures the time to write zeros
        const int MaxPrecision = 1_000;
        var digits = format.AsSpan(Math.Max(format.AsSpan().IndexOfAnyInRange('0', '9'), 0));
        if (int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var precision) && precision is > MaxPrecision and <= 999_999_999)
            return;

        var size = new ByteSize(value);
        string? text;
        try
        {
            text = size.ToString(format, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            text = null;
        }

        CheckUtf16(new char[2048]);
        CheckUtf16([]);
        CheckUtf8(new byte[2048]);
        CheckUtf8([]);

        void CheckUtf16(char[] destination)
        {
            try
            {
                var success = size.TryFormat(destination, out var charsWritten, format, CultureInfo.InvariantCulture);
                FuzzAssert.True(text is not null, "TryFormat accepts a format that ToString rejects");
                FuzzAssert.Equal(destination.Length > 0, success, "The result of TryFormat does not match the size of the destination");
                FuzzAssert.Equal(success ? text : "", destination.AsSpan(0, charsWritten).ToString(), "ToString and TryFormat write different texts");
            }
            catch (FormatException)
            {
                FuzzAssert.True(text is null, "TryFormat rejects a format that ToString accepts");
            }
        }

        void CheckUtf8(byte[] destination)
        {
            try
            {
                var success = size.TryFormat(destination, out var bytesWritten, format, CultureInfo.InvariantCulture);
                FuzzAssert.True(text is not null, "The UTF-8 TryFormat accepts a format that ToString rejects");
                FuzzAssert.Equal(destination.Length > 0, success, "The result of the UTF-8 TryFormat does not match the size of the destination");
                FuzzAssert.Equal(success ? text : "", Encoding.UTF8.GetString(destination.AsSpan(0, bytesWritten)), "ToString and the UTF-8 TryFormat write different texts");
            }
            catch (FormatException)
            {
                FuzzAssert.True(text is null, "The UTF-8 TryFormat rejects a format that ToString accepts");
            }
        }
    }

    /// <summary>The input is the bits of a <see cref="double"/>. In a decimal unit, the size is the one its text parses to: the shortest one, or all the digits of a whole <see cref="float"/>. In the other units, it is the exact product, truncated.</summary>
    [FuzzTarget("bytesize-from")]
    [FuzzSeedSource(nameof(GetFromSeeds))]
    internal static void From(long bits)
    {
        var value = BitConverter.Int64BitsToDouble(bits);
        var single = (float)value;
        foreach (var (name, factor) in Units)
        {
            var unit = (ByteSizeUnit)factor;
            if (long.IsPow2(factor))
            {
                CheckFrom(GetExactSize(value, factor), () => ByteSize.From(value, unit));
                CheckFrom(GetExactSize(single, factor), () => ByteSize.From(single, unit));
            }
            else
            {
                CheckFrom(ParseSize(value.ToString(CultureInfo.InvariantCulture) + name), () => ByteSize.From(value, unit));
                CheckFrom(ParseSize(single.ToString(float.IsInteger(single) ? "F0" : "R", CultureInfo.InvariantCulture) + name), () => ByteSize.From(single, unit));
            }
        }

        static ByteSize? ParseSize(string text) => ByteSize.TryParse(text, CultureInfo.InvariantCulture, out var size) ? size : null;

        static ByteSize? GetExactSize(double value, long factor)
        {
            // The infinities and the numbers that are too large do not fit in the reference implementation
            if (!(Math.Abs(value) < 1e19))
                return null;

            // The factor is a power of two, so the product is exact
            var exact = new BigInteger(Math.ScaleB(value, (int)long.Log2(factor)));
            return ToByteSize(exact);
        }
    }

    /// <summary>The input is the 96 bits of the digits, the scale and the sign of a <see cref="decimal"/>. The size is the exact product, truncated. In a decimal unit, it is also the one its text parses to.</summary>
    [FuzzTarget("bytesize-from-decimal")]
    [FuzzSeedSource(nameof(GetFromDecimalSeeds))]
    internal static void FromDecimal(int low, int middle, int high, byte scale, bool isNegative)
    {
        scale = (byte)(scale % 29);
        var value = new decimal(low, middle, high, isNegative, scale);
        var digits = new BigInteger(new decimal(low, middle, high, isNegative, scale: 0));
        foreach (var (name, factor) in Units)
        {
            // The division truncates toward zero
            var expected = ToByteSize(digits * factor / BigInteger.Pow(10, scale));
            CheckFrom(expected, () => ByteSize.From(value, (ByteSizeUnit)factor));

            // The parser can read a size in a binary unit as a double
            if (factor > 1 && long.IsPow2(factor))
                continue;

            ByteSize? parsed = ByteSize.TryParse(value.ToString(CultureInfo.InvariantCulture) + name, CultureInfo.InvariantCulture, out var size) ? size : null;
            FuzzAssert.Equal(expected, parsed, "The text of the number parses to another size");
        }
    }

    /// <summary>The input is a <see cref="ulong"/>. The size is the exact product.</summary>
    [FuzzTarget("bytesize-from-uint64")]
    [FuzzSeedSource(nameof(GetFromUInt64Seeds))]
    internal static void FromUInt64(ulong value)
    {
        foreach (var (_, factor) in Units)
        {
            CheckFrom(ToByteSize(new BigInteger(value) * factor), () => ByteSize.From(value, (ByteSizeUnit)factor));
        }
    }

    private static ByteSize? ToByteSize(BigInteger value) => value >= long.MinValue && value <= long.MaxValue ? new ByteSize((long)value) : null;

    private static void CheckFrom(ByteSize? expected, Func<ByteSize> create)
    {
        ByteSize? actual;
        try
        {
            actual = create();
        }
        catch (OverflowException)
        {
            actual = null;
        }

        FuzzAssert.Equal(expected, actual, "The size is not the expected one");
    }

    private static bool TryParseUtf8<T>(ReadOnlySpan<byte> text, IFormatProvider provider, out T? value)
        where T : IUtf8SpanParsable<T>
    {
        return T.TryParse(text, provider, out value);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetParseSeeds() => ParseExamples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));

    private static IEnumerable<(string Name, byte[] Data)> GetFormatSeeds()
    {
        foreach (var value in FormatExamples)
        {
            var data = new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(data, value);
            yield return ("value-" + value.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFormatStringSeeds()
    {
        var value = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(value, 1_510_000);
        return FormatStringExamples.Select((format, index) => FuzzSeed.FromText("format-" + index.ToString(CultureInfo.InvariantCulture), value, format));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFromSeeds()
    {
        foreach (var value in FromExamples)
        {
            var data = new byte[sizeof(long)];
            BinaryPrimitives.WriteDoubleLittleEndian(data, value);
            yield return ("value-" + value.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFromDecimalSeeds()
    {
        foreach (var value in FromDecimalExamples)
        {
            var bits = decimal.GetBits(value);
            var data = new byte[(3 * sizeof(int)) + 2];
            BinaryPrimitives.WriteInt32LittleEndian(data, bits[0]);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(sizeof(int)), bits[1]);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2 * sizeof(int)), bits[2]);
            data[^2] = value.Scale;
            data[^1] = decimal.IsNegative(value) ? (byte)1 : (byte)0;
            yield return ("value-" + value.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFromUInt64Seeds()
    {
        foreach (var value in FromUInt64Examples)
        {
            var data = new byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(data, value);
            yield return ("value-" + value.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    [GeneratedRegex(@"\A(?<sign>[+-]?)(?<integer>[0-9]*)(\.(?<fraction>[0-9]*))?(e(?<exponent>[+-]?[0-9]+))?(?<unit>([kmgtpe]i?)?b)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex SizeRegex();
}
