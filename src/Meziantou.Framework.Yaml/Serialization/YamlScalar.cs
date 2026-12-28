using System.Buffers;
using System.Diagnostics;
using Meziantou.Framework.Yaml.Schemas;
using ScalarEvent = Meziantou.Framework.Yaml.Events.Scalar;

namespace Meziantou.Framework.Yaml.Serialization;

/// <summary>
/// Provides YAML scalar parsing helpers aligned with the YAML 1.2 core schema conventions used by <see cref="YamlSerializer"/>.
/// </summary>
public static class YamlScalar
{
    private static readonly ExtendedSchema ExtendedSchema = new();
    private static readonly FailsafeSchema FailsafeSchema = new();

    // The characters of '~' and of the numbers of the core and JSON schemas, ".inf" and ".nan" included
    private static readonly SearchValues<char> CoreNumberCharacters = SearchValues.Create("0123456789+-.~xoabcdefABCDEFinIN");
    private static readonly JsonSchema JsonSchema = new();

    /// <summary>
    /// Determines whether a scalar represents YAML null (for example <c language="yaml">null</c> or <c language="yaml">~</c>).
    /// </summary>
    public static bool IsNull(ReadOnlySpan<char> value)
    {
        value = Trim(value);
        if (value.Length == 0)
        {
            return true;
        }

        return value is "~" or "null" or "Null" or "NULL";
    }

    /// <summary>
    /// Parses a YAML boolean scalar (<c>true</c>/<c>false</c>).
    /// </summary>
    public static bool TryParseBool(ReadOnlySpan<char> value, out bool result)
    {
        value = Trim(value);
        if (value is "true" or "True" or "TRUE")
        {
            result = true;
            return true;
        }

        if (value is "false" or "False" or "FALSE")
        {
            result = false;
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a YAML integer scalar into <see cref="int"/>.
    /// </summary>
    public static bool TryParseInt32(ReadOnlySpan<char> value, out int result)
    {
        if (TryParseInt64(value, out var longValue) && longValue is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)longValue;
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a YAML integer scalar into <see cref="uint"/>.
    /// </summary>
    public static bool TryParseUInt32(ReadOnlySpan<char> value, out uint result)
    {
        if (TryParseUInt64(value, out var ulongValue) && ulongValue <= uint.MaxValue)
        {
            result = (uint)ulongValue;
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a YAML integer scalar into <see cref="ulong"/>, including common base prefixes (<c>0x</c>, <c>0o</c>, <c>0b</c>) and underscores.
    /// </summary>
    public static bool TryParseUInt64(ReadOnlySpan<char> value, out ulong result)
    {
        value = Trim(value);
        if (value.Length == 0)
        {
            result = default;
            return false;
        }

        if (value[0] == '-')
        {
            result = default;
            return false;
        }

        var cleaned = value;
        if (!TryRemoveSeparators(ref cleaned))
        {
            result = default;
            return false;
        }

        if (cleaned.Length > 0 && cleaned[0] == '+')
        {
            cleaned = cleaned.Slice(1);
        }

        if (cleaned.Length >= 2 && cleaned[0] == '0')
        {
            var prefix = cleaned[1];
            if (prefix == 'x')
            {
                return TryParseUInt64Base(cleaned.Slice(2), 16, out result);
            }

            if (prefix == 'o')
            {
                return TryParseUInt64Base(cleaned.Slice(2), 8, out result);
            }

            if (prefix == 'b')
            {
                return TryParseUInt64Base(cleaned.Slice(2), 2, out result);
            }
        }

        return ulong.TryParse(cleaned, NumberStyles.None, CultureInfo.InvariantCulture, out result);
    }

    /// <summary>
    /// Parses a YAML floating-point scalar into <see cref="decimal"/>.
    /// </summary>
    public static bool TryParseDecimal(ReadOnlySpan<char> value, out decimal result)
    {
        value = Trim(value);
        if (value.Length == 0)
        {
            result = default;
            return false;
        }

        if (!IsNumberLike(value) || !TryRemoveSeparators(ref value))
        {
            result = default;
            return false;
        }

        // The parser of .NET does not read the integers with a base prefix
        if (HasBasePrefix(value))
        {
            result = default;
            return TryParseTrimmedBigInteger(value, out var integer) && TryConvertToDecimal(integer, out result);
        }

        return decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    /// <summary>
    /// Parses a YAML integer scalar into <see cref="long"/>, including common base prefixes (<c>0x</c>, <c>0o</c>, <c>0b</c>) and underscores.
    /// </summary>
    public static bool TryParseInt64(ReadOnlySpan<char> value, out long result)
    {
        value = Trim(value);
        if (value.Length == 0)
        {
            result = default;
            return false;
        }

        var cleaned = value;
        if (!TryRemoveSeparators(ref cleaned))
        {
            result = default;
            return false;
        }

        var sign = 1;
        if (cleaned.Length > 0 && (cleaned[0] == '+' || cleaned[0] == '-'))
        {
            if (cleaned[0] == '-')
            {
                sign = -1;
            }

            cleaned = cleaned.Slice(1);
        }

        if (cleaned.Length == 0)
        {
            result = default;
            return false;
        }

        ulong magnitude;
        if (cleaned.Length >= 2 && cleaned[0] == '0')
        {
            var prefix = cleaned[1];
            if (prefix == 'x')
            {
                if (!TryParseUInt64Base(cleaned.Slice(2), 16, out magnitude))
                {
                    result = default;
                    return false;
                }

                return TryApplySignedMagnitude(magnitude, sign, out result);
            }

            if (prefix == 'o')
            {
                if (!TryParseUInt64Base(cleaned.Slice(2), 8, out magnitude))
                {
                    result = default;
                    return false;
                }

                return TryApplySignedMagnitude(magnitude, sign, out result);
            }

            if (prefix == 'b')
            {
                if (!TryParseUInt64Base(cleaned.Slice(2), 2, out magnitude))
                {
                    result = default;
                    return false;
                }

                return TryApplySignedMagnitude(magnitude, sign, out result);
            }
        }

        if (!ulong.TryParse(cleaned, NumberStyles.None, CultureInfo.InvariantCulture, out magnitude))
        {
            result = default;
            return false;
        }

        return TryApplySignedMagnitude(magnitude, sign, out result);
    }

    /// <summary>
    /// Parses a YAML floating-point scalar into <see cref="double"/>, including <c>.inf</c> and <c>.nan</c>.
    /// </summary>
    public static bool TryParseDouble(ReadOnlySpan<char> value, out double result) => TryParseIeee754(value, out result);

    /// <summary>
    /// Parses a YAML scalar as a <see cref="CultureInfo"/> from its culture name (for example <c language="yaml">fr-FR</c>).
    /// </summary>
    /// <param name="value">The culture name to parse. An empty name resolves to <see cref="CultureInfo.InvariantCulture"/>.</param>
    /// <param name="result">The parsed culture.</param>
    /// <remarks>
    /// The .NET runtime also creates cultures for names that no culture has, such as <c>en-x-1</c>, and keeps each one until the process ends.
    /// Compare the name with the names that the application supports when it comes from someone else.
    /// </remarks>
    public static bool TryParseCultureInfo(string? value, [NotNullWhen(true)] out CultureInfo? result)
    {
        if (value is null)
        {
            result = null;
            return false;
        }

        try
        {
            result = CultureInfo.GetCultureInfo(value);
            return true;
        }
        catch (CultureNotFoundException)
        {
            result = null;
            return false;
        }
    }

    /// <summary>
    /// Parses a YAML floating-point scalar into an IEEE 754 floating-point type, including <c>.inf</c> and <c>.nan</c>.
    /// </summary>
    /// <typeparam name="T">The IEEE 754 floating-point type to parse.</typeparam>
    /// <param name="value">The scalar text to parse.</param>
    /// <param name="result">The parsed floating-point value.</param>
    public static bool TryParseIeee754<T>(ReadOnlySpan<char> value, out T result)
        where T : struct, IFloatingPointIeee754<T>
    {
        value = Trim(value);

        if (value is ".inf" or ".Inf" or ".INF" or "+.inf" or "+.Inf" or "+.INF")
        {
            result = T.PositiveInfinity;
            return true;
        }

        if (value is "-.inf" or "-.Inf" or "-.INF")
        {
            result = T.NegativeInfinity;
            return true;
        }

        if (value is ".nan" or ".NaN" or ".NAN")
        {
            result = T.NaN;
            return true;
        }

        // .NET also parses its own spellings, such as "NaN" or "-Infinity", which are strings in YAML.
        if (!IsNumberLike(value) || !TryRemoveSeparators(ref value))
        {
            result = default;
            return false;
        }

        // The parser of .NET does not read the integers with a base prefix
        if (HasBasePrefix(value))
        {
            result = default;
            return TryParseTrimmedBigInteger(value, out var integer) && TryConvertInteger(integer, out result);
        }

        return T.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    // "0x", "0o" or "0b", after an optional sign
    private static bool HasBasePrefix(ReadOnlySpan<char> value)
    {
        if (value.Length > 0 && value[0] is '+' or '-')
        {
            value = value[1..];
        }

        return value is ['0', 'x' or 'o' or 'b', ..];
    }

    // The scalars that GetScalarChars reads without allocating: the numbers and the keywords are short
    private const int ScalarCharsLength = 64;

    // The characters of the current scalar. When its bytes are its value and are ASCII, they are widened into the buffer
    // instead of being decoded to a string.
    private static ReadOnlySpan<char> GetScalarChars(YamlReader reader, Span<char> buffer)
    {
        if (reader.TryGetRawUtf8Scalar(out var utf8) && utf8.Length <= buffer.Length && System.Text.Ascii.ToUtf16(utf8, buffer, out var length) is System.Buffers.OperationStatus.Done)
            return buffer[..length];

        return reader.ScalarValue.AsSpan();
    }

    // The fast paths below read the bytes of the scalar when they are its value, and only accept the forms that the
    // serializer writes. They return false for any other form, which the parsers of the characters then read: an input
    // that a fast path accepts has the value that the parser of the characters gives it.

    // An integer of decimal digits, with an optional sign, that fits in a long: no underscore, no base prefix. An unsigned
    // integer has no minus sign, not even for zero.
    private static bool TryParseInt64Fast(YamlReader reader, out long result, bool unsigned = false)
    {
        result = 0;
        if (!reader.TryGetRawUtf8Scalar(out var utf8) || utf8.Length is 0 or > 18)
            return false;

        var negative = false;
        var i = 0;
        if (utf8[0] is (byte)'-' or (byte)'+')
        {
            negative = utf8[0] == '-';
            if (negative && unsigned)
                return false;

            i = 1;
            if (utf8.Length == 1)
                return false;
        }

        long value = 0;
        for (; i < utf8.Length; i++)
        {
            var digit = (uint)(utf8[i] - '0');
            if (digit > 9)
                return false;

            value = (value * 10) + digit;
        }

        result = negative ? -value : value;
        return true;
    }

    // Resolves a plain scalar without tag from its bytes, when they are its value: a word that is not null nor a boolean is a
    // string, as only a scalar that starts with a digit or a dot, after an optional sign, can be a number. A decimal integer
    // and a floating-point number in decimal notation are read without decoding the scalar. Returns false for the other
    // forms, which the parsers of the characters read.
    private static bool TryResolvePlainObjectFast(YamlReader reader, bool isKey, out object? result)
    {
        result = null;
        if (!reader.TryGetRawUtf8Scalar(out var utf8))
            return false;

        // The bytes of a plain scalar have no surrounding spaces
        if (utf8.IsEmpty)
            return true;

        var first = utf8[0];
        var c = first is (byte)'+' or (byte)'-' && utf8.Length > 1 ? utf8[1] : first;

        // A number cannot start with an underscore: "_12" and "+_1" are strings
        if (char.IsAsciiDigit((char)c) || c == '.')
        {
            if (TryParseInt64Fast(reader, out var integer))
            {
                result = integer;
                return true;
            }

            // A fraction or an exponent is not an integer of any base, so the parsers of the characters would read it as a
            // floating-point number. The underscores, which they remove, and the base prefixes are left to them.
            if (utf8.IndexOfAny((byte)'.', (byte)'e', (byte)'E') >= 0 &&
                utf8.IndexOfAny((byte)'_', (byte)'x', (byte)'o') < 0 &&
                !IsBinaryPrefixed(utf8) &&
                (TryParseDoubleDigits(utf8, out var floating) || double.TryParse(utf8, NumberStyles.Float, CultureInfo.InvariantCulture, out floating)))
            {
                result = floating;
                return true;
            }

            return false;
        }

        switch (first)
        {
            case (byte)'~' when utf8.Length == 1:
                return true;

            case (byte)'n' or (byte)'N' when utf8.SequenceEqual("null"u8) || utf8.SequenceEqual("Null"u8) || utf8.SequenceEqual("NULL"u8):
                return true;

            case (byte)'t' or (byte)'T' when utf8.SequenceEqual("true"u8) || utf8.SequenceEqual("True"u8) || utf8.SequenceEqual("TRUE"u8):
                result = true;
                return true;

            case (byte)'f' or (byte)'F' when utf8.SequenceEqual("false"u8) || utf8.SequenceEqual("False"u8) || utf8.SequenceEqual("FALSE"u8):
                result = false;
                return true;
        }

        result = isKey ? reader.GetKeyString() : reader.ScalarValue ?? string.Empty;
        return true;
    }

    // "0b1e1", after an optional sign: the integer parsers read the digits after the prefix in base 2
    private static bool IsBinaryPrefixed(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > 0 && utf8[0] is (byte)'+' or (byte)'-')
        {
            utf8 = utf8[1..];
        }

        return utf8.Length >= 2 && utf8[0] == '0' && utf8[1] == 'b';
    }

    // A number that starts with a digit or a dot, optionally after a sign, without underscore or surrounding spaces
    private static bool TryGetSimpleNumber(YamlReader reader, out ReadOnlySpan<byte> utf8)
    {
        if (!reader.TryGetRawUtf8Scalar(out utf8) || utf8.IsEmpty || utf8.Length > ScalarCharsLength)
            return false;

        var first = utf8[0] is (byte)'+' or (byte)'-' ? 1 : 0;
        return first < utf8.Length && (char.IsAsciiDigit((char)utf8[first]) || utf8[first] == '.') && char.IsAsciiDigit((char)utf8[^1]) && !utf8.Contains((byte)'_');
    }

    private static bool TryParseDecimalFast(YamlReader reader, out decimal result)
    {
        result = default;
        return TryGetSimpleNumber(reader, out var utf8) && (TryParseDecimalDigits(utf8, out result) || decimal.TryParse(utf8, NumberStyles.Float, CultureInfo.InvariantCulture, out result));
    }

    private static bool TryParseDoubleFast(YamlReader reader, out double result)
    {
        result = default;
        return TryGetSimpleNumber(reader, out var utf8) && (TryParseDoubleDigits(utf8, out result) || double.TryParse(utf8, NumberStyles.Float, CultureInfo.InvariantCulture, out result));
    }

    // The powers of ten that a double represents exactly
    private static ReadOnlySpan<double> ExactPowersOfTen => [1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22];

    // Reads a number in decimal notation without exponent, such as -12.50, of at most 19 digits: they fit in an ulong. The
    // number parsing of the BCL has a fixed cost that is larger than reading such a number.
    private static bool TryReadDecimalDigits(ReadOnlySpan<byte> utf8, out ulong digits, out int scale, out bool negative)
    {
        digits = 0;
        scale = 0;
        negative = false;
        var i = 0;
        if (utf8.Length > 0 && utf8[0] is (byte)'+' or (byte)'-')
        {
            negative = utf8[0] == '-';
            i = 1;
        }

        var count = 0;
        var dot = -1;
        for (; i < utf8.Length; i++)
        {
            var c = utf8[i];
            var digit = (uint)(c - '0');
            if (digit <= 9)
            {
                if (++count > 19)
                    return false;

                digits = (digits * 10) + digit;
            }
            else if (c == '.' && dot < 0)
            {
                dot = i;
            }
            else
            {
                return false;
            }
        }

        if (count == 0)
            return false;

        scale = dot < 0 ? 0 : utf8.Length - dot - 1;
        return true;
    }

    // Reads a number in decimal notation like double.Parse, which rounds it correctly. Up to 2^53, the digits and the power
    // of ten are exact doubles, whose quotient IEEE 754 rounds correctly (Clinger's fast path). Larger digits, such as the 17
    // digits of most doubles that the serializer writes, are rounded with the algorithm of Eisel and Lemire.
    internal static bool TryParseDoubleDigits(ReadOnlySpan<byte> utf8, out double result)
    {
        if (!TryReadDecimalDigits(utf8, out var digits, out var scale, out var negative))
        {
            result = default;
            return false;
        }

        var value = digits <= (1UL << 53) ? (double)digits / ExactPowersOfTen[scale] : ComputeDouble(digits, -scale);
        result = negative ? -value : value;
        return true;
    }

    // The 128 most significant bits of 5^q for q from -19 to 0, rounded up for the negative powers, as in the fast_float
    // library: YamlScalarTests computes them again
    internal static ReadOnlySpan<ulong> PowersOfFive128 =>
    [
        0xEC1E4A7DB69561A5, 0x2B31E9E3D06C32E6, // 5^-19
        0x9392EE8E921D5D07, 0x3AFF322E62439FD0, // 5^-18
        0xB877AA3236A4B449, 0x09BEFEB9FAD487C3, // 5^-17
        0xE69594BEC44DE15B, 0x4C2EBE687989A9B4, // 5^-16
        0x901D7CF73AB0ACD9, 0x0F9D37014BF60A11, // 5^-15
        0xB424DC35095CD80F, 0x538484C19EF38C95, // 5^-14
        0xE12E13424BB40E13, 0x2865A5F206B06FBA, // 5^-13
        0x8CBCCC096F5088CB, 0xF93F87B7442E45D4, // 5^-12
        0xAFEBFF0BCB24AAFE, 0xF78F69A51539D749, // 5^-11
        0xDBE6FECEBDEDD5BE, 0xB573440E5A884D1C, // 5^-10
        0x89705F4136B4A597, 0x31680A88F8953031, // 5^-9
        0xABCC77118461CEFC, 0xFDC20D2B36BA7C3E, // 5^-8
        0xD6BF94D5E57A42BC, 0x3D32907604691B4D, // 5^-7
        0x8637BD05AF6C69B5, 0xA63F9A49C2C1B110, // 5^-6
        0xA7C5AC471B478423, 0x0FCF80DC33721D54, // 5^-5
        0xD1B71758E219652B, 0xD3C36113404EA4A9, // 5^-4
        0x83126E978D4FDF3B, 0x645A1CAC083126EA, // 5^-3
        0xA3D70A3D70A3D70A, 0x3D70A3D70A3D70A4, // 5^-2
        0xCCCCCCCCCCCCCCCC, 0xCCCCCCCCCCCCCCCD, // 5^-1
        0x8000000000000000, 0x0000000000000000, // 5^0
    ];

    // The double nearest to w * 10^q, for 0 < w < 10^19 and -19 <= q <= 0, by the algorithm of Eisel and Lemire as the
    // fast_float library implements it: the product of w with 128 bits of 5^q always determines the rounding (Mushtak and
    // Lemire, "Fast number parsing without fallback"). The value is between 10^-19 and 10^19: it is neither subnormal nor
    // infinite.
    private static double ComputeDouble(ulong w, int q)
    {
        Debug.Assert(w != 0 && q is >= -19 and <= 0);

        // The precision of the product that determines the rounding: the 52 bits of the mantissa, and 3 more
        const int MantissaExplicitBits = 52;
        const ulong PrecisionMask = ulong.MaxValue >> (MantissaExplicitBits + 3);

        var leadingZeros = BitOperations.LeadingZeroCount(w);
        w <<= leadingZeros;

        var index = 2 * (q + 19);
        var high = Math.BigMul(w, PowersOfFive128[index], out var low);
        if ((high & PrecisionMask) == PrecisionMask)
        {
            var secondHigh = Math.BigMul(w, PowersOfFive128[index + 1], out _);
            low += secondHigh;
            if (secondHigh > low)
            {
                high++;
            }
        }

        var upperBit = (int)(high >> 63);
        var shift = upperBit + 64 - MantissaExplicitBits - 3;
        var mantissa = high >> shift;

        // The binary exponent of 10^q is floor(q * log2(10)), and the exponent of a double is biased by 1023
        var power2 = ((((152170 + 65536) * q) >> 16) + 63) + upperBit - leadingZeros + 1023;

        // A value right between two doubles rounds to the even one. Only the products of the powers of five that fit in 64
        // bits can be exactly between them.
        if (low <= 1 && q >= -4 && (mantissa & 3) == 1 && (mantissa << shift) == high)
        {
            mantissa &= ~1UL;
        }

        mantissa += mantissa & 1;
        mantissa >>= 1;
        if (mantissa >= (2UL << MantissaExplicitBits))
        {
            mantissa = 1UL << MantissaExplicitBits;
            power2++;
        }

        mantissa &= ~(1UL << MantissaExplicitBits);
        return BitConverter.Int64BitsToDouble((long)(mantissa | ((ulong)power2 << MantissaExplicitBits)));
    }

    // A decimal is its digits and its scale, which keeps the trailing zeros like decimal.Parse
    internal static bool TryParseDecimalDigits(ReadOnlySpan<byte> utf8, out decimal result)
    {
        if (TryReadDecimalDigits(utf8, out var digits, out var scale, out var negative))
        {
            result = new decimal((int)(uint)digits, (int)(uint)(digits >> 32), 0, negative, (byte)scale);
            return true;
        }

        result = default;
        return false;
    }

    // The round-trip format in UTC or without offset, such as 2024-01-01T00:00:00.0000000Z, which the serializer writes
    private static bool TryParseDateTimeFast(YamlReader reader, out DateTime result)
    {
        result = default;
        return reader.TryGetRawUtf8Scalar(out var utf8) &&
            (utf8.Length == 27 || (utf8.Length == 28 && utf8[^1] == 'Z')) &&
            System.Buffers.Text.Utf8Parser.TryParse(utf8, out result, out var consumed, 'O') &&
            consumed == utf8.Length;
    }

    /// <summary>
    /// Parses the current scalar token as a date and time in the round-trip format, with the invariant culture.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed date and time.</param>
    /// <returns><see langword="true"/> when the scalar is a date and time.</returns>
    public static bool TryParseDateTime(YamlReader reader, out DateTime result)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (TryParseDateTimeFast(reader, out result))
            return true;

        return DateTime.TryParse(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out result);
    }

    /// <summary>
    /// Parses the current scalar token as a date and time with an offset in the round-trip format, with the invariant culture.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed date and time with an offset.</param>
    /// <returns><see langword="true"/> when the scalar is a date and time with an offset.</returns>
    public static bool TryParseDateTimeOffset(YamlReader reader, out DateTimeOffset result)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return DateTimeOffset.TryParse(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out result);
    }

    /// <summary>
    /// Determines whether the current scalar token represents YAML null while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    public static bool IsNull(YamlReader reader)
    {
        if (reader.TokenType != YamlTokenType.Scalar)
        {
            return false;
        }

        if (reader.Options.UseSchema)
        {
            return TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                   string.Equals(defaultTag, JsonSchema.NullShortTag, StringComparison.Ordinal) &&
                   value is null;
        }

        // Without tag, only a plain scalar can be null: the bytes of most scalars are then their value
        if (reader.Tag is null)
        {
            if (!IsPlainStyle(reader.ScalarStyle))
                return false;

            if (reader.TryGetRawUtf8Scalar(out var utf8))
            {
                // A longer scalar is null only when it is "null" between spaces
                if (utf8.Length > 4 && utf8[0] is not ((byte)' ' or (byte)'\t') && utf8[^1] is not ((byte)' ' or (byte)'\t'))
                    return false;

                utf8 = utf8.Trim(" \t"u8);
                return utf8.IsEmpty || utf8.SequenceEqual("~"u8) || utf8.SequenceEqual("null"u8) || utf8.SequenceEqual("Null"u8) || utf8.SequenceEqual("NULL"u8);
            }
        }

        // An explicit tag other than !!null, such as "!!int" on an empty scalar, is not null even if the text is.
        if (HasStringTag(reader) || HasBinaryTag(reader) || (HasCoreScalarTag(reader) && !IsNullTag(reader)))
        {
            return false;
        }

        return IsNull(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), reader.ScalarStyle);
    }

    /// <summary>Decodes the current token when it is a scalar with the <c language="yaml">!!binary</c> tag, whose text is Base64. The reader does not move.</summary>
    /// <param name="reader">The reader positioned on a value.</param>
    /// <param name="value">The decoded bytes.</param>
    /// <returns><see langword="true"/> when the token is a <c language="yaml">!!binary</c> scalar; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="YamlException">The text of the scalar is not valid Base64.</exception>
    public static bool TryGetBinary(YamlReader reader, [NotNullWhen(true)] out byte[]? value)
    {
        ArgumentNullException.ThrowIfNull(reader);

        if (reader.TokenType != YamlTokenType.Scalar || !HasBinaryTag(reader))
        {
            value = null;
            return false;
        }

        try
        {
            // The line breaks and the spaces that split a long text are ignored
            value = Convert.FromBase64String(reader.ScalarValue ?? "");
            return true;
        }
        catch (FormatException exception)
        {
            throw new YamlException(reader.SourceName, reader.Start, reader.End, "The value of a '!!binary' scalar is not valid Base64.", exception);
        }
    }

    /// <summary>
    /// Parses the current scalar token as a YAML boolean while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed boolean value.</param>
    public static bool TryParseBool(YamlReader reader, out bool result)
    {
        if (reader.Options.UseSchema)
        {
            if (TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                string.Equals(defaultTag, JsonSchema.BoolShortTag, StringComparison.Ordinal) &&
                value is bool boolean)
            {
                result = boolean;
                return true;
            }

            result = default;
            return false;
        }

        if (reader.TryGetRawUtf8Scalar(out var utf8))
        {
            if (utf8.SequenceEqual("true"u8))
            {
                result = true;
                return true;
            }

            if (utf8.SequenceEqual("false"u8))
            {
                result = false;
                return true;
            }
        }

        return TryParseBool(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    /// <summary>
    /// Parses the current scalar token as a YAML integer while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed integer value.</param>
    public static bool TryParseInt32(YamlReader reader, out int result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal) &&
                TryConvertToInt64(value, out var parsed) &&
                parsed is >= int.MinValue and <= int.MaxValue)
            {
                result = (int)parsed;
                return true;
            }

            result = default;
            return false;
        }

        if (TryParseInt64Fast(reader, out var fast) && fast is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)fast;
            return true;
        }

        return TryParseInt32(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    /// <summary>
    /// Parses the current scalar token as an unsigned YAML integer while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed unsigned integer value.</param>
    public static bool TryParseUInt32(YamlReader reader, out uint result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal) &&
                TryConvertToUInt64(value, out var parsed) &&
                parsed <= uint.MaxValue)
            {
                result = (uint)parsed;
                return true;
            }

            result = default;
            return false;
        }

        if (TryParseInt64Fast(reader, out var fast, unsigned: true) && fast <= uint.MaxValue)
        {
            result = (uint)fast;
            return true;
        }

        return TryParseUInt32(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    /// <summary>
    /// Parses the current scalar token as an unsigned YAML integer while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed unsigned integer value.</param>
    public static bool TryParseUInt64(YamlReader reader, out ulong result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal) &&
                TryConvertToUInt64(value, out result))
            {
                return true;
            }

            result = default;
            return false;
        }

        if (TryParseInt64Fast(reader, out var fast, unsigned: true))
        {
            result = (ulong)fast;
            return true;
        }

        return TryParseUInt64(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    /// <summary>
    /// Parses the current scalar token as a YAML integer while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed integer value.</param>
    public static bool TryParseInt64(YamlReader reader, out long result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal) &&
                TryConvertToInt64(value, out result))
            {
                return true;
            }

            result = default;
            return false;
        }

        if (TryParseInt64Fast(reader, out result))
            return true;

        return TryParseInt64(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    /// <summary>
    /// Parses the current scalar token as a 128-bit YAML integer while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed integer value.</param>
    public static bool TryParseInt128(YamlReader reader, out Int128 result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaInteger(reader, out var value) && value >= Int128.MinValue && value <= Int128.MaxValue)
            {
                result = (Int128)value;
                return true;
            }

            result = default;
            return false;
        }

        if (TryParseInt64Fast(reader, out var fast))
        {
            result = fast;
            return true;
        }

        result = default;
        if (!TryParseInteger128(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out var isNegative, out var magnitude))
            return false;

        // The magnitude of Int128.MinValue is one more than the one of Int128.MaxValue
        if (magnitude > (UInt128)Int128.MaxValue + (isNegative ? UInt128.One : UInt128.Zero))
            return false;

        result = isNegative ? unchecked((Int128)(UInt128.Zero - magnitude)) : (Int128)magnitude;
        return true;
    }

    /// <summary>
    /// Parses the current scalar token as an unsigned 128-bit YAML integer while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed unsigned integer value.</param>
    public static bool TryParseUInt128(YamlReader reader, out UInt128 result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaInteger(reader, out var value) && value.Sign >= 0 && value <= UInt128.MaxValue)
            {
                result = (UInt128)value;
                return true;
            }

            result = default;
            return false;
        }

        if (TryParseInt64Fast(reader, out var fast, unsigned: true))
        {
            result = (UInt128)fast;
            return true;
        }

        // Zero can be written with a minus sign
        return TryParseInteger128(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out var isNegative, out result) && (!isNegative || result == UInt128.Zero);
    }

    /// <summary>
    /// Parses the current scalar token as a YAML integer of any magnitude while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed integer value.</param>
    public static bool TryParseBigInteger(YamlReader reader, out System.Numerics.BigInteger result)
    {
        if (AppliesSchema(reader))
            return TryResolveSchemaInteger(reader, out result);

        if (TryParseInt64Fast(reader, out var fast))
        {
            result = fast;
            return true;
        }

        return TryParseBigInteger(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    // The schemas decode an integer into the narrowest type that can hold it
    private static bool TryResolveSchemaInteger(YamlReader reader, out System.Numerics.BigInteger result)
    {
        result = default;
        if (!TryResolveSchemaScalar(reader, out var defaultTag, out var value) || !string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal))
            return false;

        switch (value)
        {
            case int intValue:
                result = intValue;
                return true;
            case long longValue:
                result = longValue;
                return true;
            case ulong ulongValue:
                result = ulongValue;
                return true;
            case System.Numerics.BigInteger bigInteger:
                result = bigInteger;
                return true;
            default:
                return false;
        }
    }

    // The sign and the magnitude of an integer, with the forms of TryParseBigInteger, when the magnitude fits in 128 bits:
    // a longer scalar is rejected at its first digit that does not fit
    private static bool TryParseInteger128(ReadOnlySpan<char> value, out bool isNegative, out UInt128 magnitude)
    {
        isNegative = false;
        magnitude = UInt128.Zero;
        value = Trim(value);
        if (!TryRemoveSeparators(ref value))
            return false;

        if (value.Length > 0 && value[0] is '+' or '-')
        {
            isNegative = value[0] == '-';
            value = value[1..];
        }

        var numberBase = 10u;
        if (value.Length >= 2 && value[0] == '0' && value[1] is 'x' or 'o' or 'b')
        {
            numberBase = value[1] switch
            {
                'x' => 16u,
                'o' => 8u,
                _ => 2u,
            };

            value = value[2..];
        }

        if (value.Length == 0)
            return false;

        var maxBeforeDigit = UInt128.MaxValue / numberBase;
        foreach (var c in value)
        {
            var digit = c switch
            {
                >= '0' and <= '9' => (uint)(c - '0'),
                >= 'a' and <= 'f' => (uint)(c - 'a' + 10),
                >= 'A' and <= 'F' => (uint)(c - 'A' + 10),
                _ => uint.MaxValue,
            };

            if (digit >= numberBase || magnitude > maxBeforeDigit)
                return false;

            magnitude *= numberBase;
            if (magnitude > UInt128.MaxValue - digit)
                return false;

            magnitude += digit;
        }

        return true;
    }

    /// <summary>
    /// Resolves the text of a dictionary key that is written plain to the value it is read back as, when the key is read as
    /// an <see cref="object"/>. A text that resolves to no other value is a string.
    /// </summary>
    internal static object ResolvePlainKey(string text, YamlSerializerOptions options)
    {
        if (options.UseSchema)
        {
            var scalar = new ScalarEvent(anchor: null, tag: null, text, ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false);
            if (GetSchema(options.Schema).TryParse(scalar, decodeValue: true, out _, out var value))
                return value is int narrowInteger ? (long)narrowInteger : value ?? text;

            return text;
        }

        if (IsNull(text))
            return text;

        if (TryParseBool(text, out var boolean))
            return boolean;

        if (TryParseInt64(text, out var integer))
            return integer;

        if (TryParseUInt64(text, out var unsignedInteger))
            return unsignedInteger;

        if (TryParseBigInteger(text, out System.Numerics.BigInteger bigInteger))
            return bigInteger;

        return TryParseDouble(text, out var floating) ? floating : text;
    }

    /// <summary>
    /// Parses the current scalar token as a YAML floating-point value while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed floating-point value.</param>
    public static bool TryParseDouble(YamlReader reader, out double result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                (string.Equals(defaultTag, JsonSchema.FloatShortTag, StringComparison.Ordinal) ||
                 string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal)) &&
                TryConvertToDouble(value, out result))
            {
                return true;
            }

            result = default;
            return false;
        }

        if (TryParseDoubleFast(reader, out result))
            return true;

        return TryParseDouble(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    /// <summary>
    /// Parses the current scalar token as a YAML decimal value while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed decimal value.</param>
    public static bool TryParseDecimal(YamlReader reader, out decimal result)
    {
        if (AppliesSchema(reader))
        {
            if (TryResolveSchemaScalar(reader, out var defaultTag, out var value) &&
                (string.Equals(defaultTag, JsonSchema.FloatShortTag, StringComparison.Ordinal) ||
                 string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal)))
            {
                // An integer the schema decoded into an integral type converts exactly, and it is the only form
                // that carries the base the scalar was written in. Any other value went through a floating-point
                // type, which drops digits a decimal can hold, so the original text is parsed instead.
                if (IsIntegral(value))
                {
                    return TryConvertToDecimal(value, out result);
                }

                if (TryParseDecimal(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result))
                {
                    return true;
                }

                return TryConvertToDecimal(value, out result);
            }

            result = default;
            return false;
        }

        if (TryParseDecimalFast(reader, out result))
            return true;

        return TryParseDecimal(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    /// <summary>
    /// Parses the current scalar token as an IEEE 754 floating-point value while honoring scalar style and <see cref="YamlSerializerOptions.UseSchema"/>.
    /// </summary>
    /// <typeparam name="T">The IEEE 754 floating-point type to parse.</typeparam>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed floating-point value.</param>
    public static bool TryParseIeee754<T>(YamlReader reader, out T result)
        where T : struct, IFloatingPointIeee754<T>
    {
        if (AppliesSchema(reader))
        {
            if (!TryResolveSchemaScalar(reader, out var defaultTag, out var value) ||
                (!string.Equals(defaultTag, JsonSchema.FloatShortTag, StringComparison.Ordinal) &&
                 !string.Equals(defaultTag, JsonSchema.IntShortTag, StringComparison.Ordinal)))
            {
                result = default;
                return false;
            }

            // An integer can be written in a base that the parser of the target type does not read: its value is converted
            switch (value)
            {
                case int intValue:
                    return TryConvertInteger(intValue, out result);
                case long longValue:
                    return TryConvertInteger(longValue, out result);
                case ulong ulongValue:
                    return TryConvertInteger(ulongValue, out result);
                case System.Numerics.BigInteger bigInteger:
                    return TryConvertInteger(bigInteger, out result);
            }

            // The schema resolves the other numbers to a double, which cannot represent every value of the target type and
            // would be rounded twice: the text is parsed by the target type.
            return TryParseIeee754(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
        }

        if (TryGetSimpleNumber(reader, out var utf8) && T.TryParse(utf8, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            return true;

        return TryParseIeee754(GetScalarChars(reader, stackalloc char[ScalarCharsLength]), out result);
    }

    // The decimal digits are parsed by the target type, which rounds the integer once, whatever its magnitude
    private static bool TryConvertInteger<T>(System.Numerics.BigInteger value, out T result)
        where T : struct, IFloatingPointIeee754<T>
    {
        // Every type overflows far below this magnitude (the largest Decimal128 is less than 2^20414), so the decimal digits
        // of a huge integer, which are slow to compute, are not needed
        const int MaxBitLength = 32_768;
        if (value.GetBitLength() > MaxBitLength)
        {
            result = value.Sign < 0 ? T.NegativeInfinity : T.PositiveInfinity;
            return true;
        }

        return T.TryParse(value.ToString(CultureInfo.InvariantCulture), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);
    }

    /// <summary>
    /// Parses the current scalar token as an enum value: the name of a member, whatever its case, or a number in the range
    /// of the underlying type. When <see cref="YamlSerializerOptions.UseSchema"/> is set, a number with an explicit scalar
    /// tag other than <c>!!int</c>, such as <c>!!str</c>, is rejected.
    /// </summary>
    /// <typeparam name="TEnum">The enum type to parse.</typeparam>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="result">The parsed enum value.</param>
    public static bool TryParseEnum<TEnum>(YamlReader reader, out TEnum result)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(reader);

        var text = reader.ScalarValue ?? string.Empty;

        // Enum.TryParse also reads the decimal numbers, which the schema may not resolve to the same integer
        var isSchemaNumber = reader.Options.UseSchema && StartsLikeEnumNumber(text);
        if (isSchemaNumber)
        {
            if (TryParseEnumNumber(reader, out result))
                return true;

            if (HasStringTag(reader) || HasCoreScalarTag(reader))
                return false;
        }

        // The names of two members can differ by their case only
        if (Enum.TryParse(text, ignoreCase: false, out result) || Enum.TryParse(text, ignoreCase: true, out result))
            return true;

        return !isSchemaNumber && TryParseEnumNumber(reader, out result);

        static bool StartsLikeEnumNumber(ReadOnlySpan<char> text)
        {
            text = text.TrimStart();
            return text.Length > 0 && (char.IsAsciiDigit(text[0]) || text[0] is '+' or '-');
        }
    }

    /// <summary>
    /// Parses the current scalar token as a value of an enum with the <see cref="FlagsAttribute"/> whose members have custom
    /// YAML names. Besides the forms of <see cref="TryParseEnum{TEnum}(YamlReader, out TEnum)"/>, a combination of members
    /// separated by commas can use the custom names. The names are matched ignoring the case.
    /// </summary>
    /// <typeparam name="TEnum">The enum type to parse.</typeparam>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    /// <param name="customNames">The values that have a custom name, and their names.</param>
    /// <param name="result">The parsed enum value.</param>
    /// <remarks>
    /// This method is part of the infrastructure used by the source generator and reflection-based serialization.
    /// It is not intended to be used directly.
    /// </remarks>
    public static bool TryParseEnumFlags<TEnum>(YamlReader reader, ReadOnlySpan<KeyValuePair<TEnum, string>> customNames, out TEnum result)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(reader);

        return TryParseCustomFlags(reader.ScalarValue, customNames, out result) || TryParseEnum(reader, out result);
    }

    private static bool TryParseCustomFlags<TEnum>(ReadOnlySpan<char> text, ReadOnlySpan<KeyValuePair<TEnum, string>> customNames, out TEnum result)
        where TEnum : struct, Enum
    {
        result = default;
        if (!text.Contains(','))
            return false;

        var bits = 0UL;
        foreach (var range in text.Split(','))
        {
            var name = text[range].Trim();
            if (!TryGetValue(name, customNames, out var value))
                return false;

            bits |= GetEnumBits(value);
        }

        result = (TEnum)Enum.ToObject(typeof(TEnum), bits);
        return true;

        static bool TryGetValue(ReadOnlySpan<char> name, ReadOnlySpan<KeyValuePair<TEnum, string>> customNames, out TEnum value)
        {
            foreach (var (customValue, customName) in customNames)
            {
                if (name.Equals(customName, StringComparison.OrdinalIgnoreCase))
                {
                    value = customValue;
                    return true;
                }
            }

            // Enum.TryParse also reads numbers, which cannot be a part of a combination
            value = default;
            return name.Length > 0 && !char.IsAsciiDigit(name[0]) && name[0] is not ('+' or '-') &&
                (Enum.TryParse(name, ignoreCase: false, out value) || Enum.TryParse(name, ignoreCase: true, out value));
        }
    }

    /// <summary>
    /// Formats a value of an enum with the <see cref="FlagsAttribute"/> that has no custom YAML name itself, but whose members
    /// can have one: a combination of members is written with their names, separated by commas.
    /// </summary>
    /// <typeparam name="TEnum">The enum type to format.</typeparam>
    /// <param name="value">The value to format.</param>
    /// <param name="customNames">The values that have a custom name, and their names.</param>
    /// <returns>The names of the members, or a number when the value is not a combination of members, or when the names cannot be separated by commas.</returns>
    /// <remarks>
    /// This method is part of the infrastructure used by the source generator and reflection-based serialization.
    /// It is not intended to be used directly.
    /// </remarks>
    public static string FormatEnumFlags<TEnum>(TEnum value, ReadOnlySpan<KeyValuePair<TEnum, string>> customNames)
        where TEnum : struct, Enum
    {
        var text = FormatEnumName(value);
        if (!text.Contains(',', StringComparison.Ordinal))
            return text;

        // "a, b" would be ambiguous if a name contained a comma, and the spaces around the names are ignored
        foreach (var (_, customName) in customNames)
        {
            if (customName.Length == 0 || customName.Contains(',', StringComparison.Ordinal) || customName.AsSpan().Trim().Length != customName.Length)
                return FormatEnumNumber(value);
        }

        var names = text.Split(", ");
        for (var i = 0; i < names.Length; i++)
        {
            var member = Enum.Parse<TEnum>(names[i]);

            // The last name wins when several members have the same value, as when the value is written alone
            for (var j = customNames.Length - 1; j >= 0; j--)
            {
                if (EqualityComparer<TEnum>.Default.Equals(customNames[j].Key, member))
                {
                    names[i] = customNames[j].Value;
                    break;
                }
            }
        }

        return string.Join(", ", names);
    }

    internal static string FormatEnumName<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        var name = value.ToString();
        if (name.Length == 0 || char.IsAsciiDigit(name[0]) || char.IsLetter(name[0]) || name[0] == '_' || char.GetUnicodeCategory(name[0]) == UnicodeCategory.LetterNumber)
            return name;

        // A value without a name is formatted as a number, and the negative sign of the current culture is not
        // always '-' (ar-SA prefixes it with a directional mark), so the number is formatted with the invariant culture.
        return FormatEnumNumber(value);
    }

    private static string FormatEnumNumber<TEnum>(TEnum value)
        where TEnum : struct, Enum
        => IsSignedEnum<TEnum>()
            ? Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)
            : Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

    private static ulong GetEnumBits<TEnum>(TEnum value)
        where TEnum : struct, Enum
        => IsSignedEnum<TEnum>()
            ? unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture))
            : Convert.ToUInt64(value, CultureInfo.InvariantCulture);

    private static bool IsSignedEnum<TEnum>()
        where TEnum : struct, Enum
        => Type.GetTypeCode(typeof(TEnum)) is TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64;

    private static bool TryParseEnumNumber<TEnum>(YamlReader reader, out TEnum result)
        where TEnum : struct, Enum
    {
        result = default;
        if (!TryParseInt128(reader, out var value))
            return false;

        // Enum.ToObject truncates the values that the underlying type cannot hold
        (Int128 Min, Int128 Max) range = Type.GetTypeCode(typeof(TEnum)) switch
        {
            TypeCode.SByte => (sbyte.MinValue, sbyte.MaxValue),
            TypeCode.Byte => (byte.MinValue, byte.MaxValue),
            TypeCode.Int16 => (short.MinValue, short.MaxValue),
            TypeCode.UInt16 => (ushort.MinValue, ushort.MaxValue),
            TypeCode.Int32 => (int.MinValue, int.MaxValue),
            TypeCode.UInt32 => (uint.MinValue, uint.MaxValue),
            TypeCode.Int64 => (long.MinValue, long.MaxValue),
            TypeCode.UInt64 => (ulong.MinValue, ulong.MaxValue),
            _ => (Int128.MaxValue, Int128.MinValue),
        };

        if (value < range.Min || value > range.Max)
            return false;

        result = value < Int128.Zero
            ? (TEnum)Enum.ToObject(typeof(TEnum), (long)value)
            : (TEnum)Enum.ToObject(typeof(TEnum), (ulong)value);
        return true;
    }

    /// <summary>
    /// Determines whether the current scalar token is a number, or a string that contains one: a quoted scalar, or a scalar
    /// tagged as a string, is read from its text even if <see cref="YamlSerializerOptions.UseSchema"/> is set.
    /// </summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    public static bool IsNumberOrNumberInString(YamlReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var readsNumbersFromStrings = reader.ReadsNumbersFromStrings;
        reader.ReadsNumbersFromStrings = true;
        try
        {
            return TryParseBigInteger(reader, out _) || TryParseDouble(reader, out _);
        }
        finally
        {
            reader.ReadsNumbersFromStrings = readsNumbersFromStrings;
        }
    }

    // Whether the current scalar is resolved by the schema to be read as a number
    private static bool AppliesSchema(YamlReader reader)
        => reader.Options.UseSchema && !(reader.ReadsNumbersFromStrings && IsString(reader));

    private static bool IsString(YamlReader reader)
        => reader.Tag is null ? !IsPlainStyle(reader.ScalarStyle) : HasStringTag(reader);

    /// <summary>Resolves the current scalar token to the CLR value implied by the scalar style, tag, and schema options.</summary>
    /// <param name="reader">The reader positioned on a scalar token.</param>
    public static object? ResolveObject(YamlReader reader) => ResolveObject(reader, isKey: false);

    /// <summary>Resolves a mapping key like <see cref="ResolveObject(YamlReader)"/>: a key that reads as a string shares its value with the earlier keys of the same text.</summary>
    internal static object? ResolveMappingKey(YamlReader reader) => ResolveObject(reader, isKey: true);

    private static object? ResolveObject(YamlReader reader, bool isKey)
    {
        if (reader.Options.UseSchema || HasCoreScalarTag(reader))
        {
            if (TryResolveSchemaScalar(reader, out var tag, out var value))
            {
                // The schemas decode an integer into the narrowest type, but an untyped integer is a long, as it is
                // when the schema is not used
                return value is int narrowInteger ? (long)narrowInteger : value;
            }

            // A node whose content does not match its explicit tag, such as "!!int abc", is invalid.
            if (HasCoreScalarTag(reader))
            {
                throw YamlThrowHelper.ThrowInvalidScalar(reader, $"The scalar '{reader.ScalarValue}' is not a valid '{tag}' value.");
            }

            return reader.ScalarValue ?? string.Empty;
        }

        if (!IsPlainStyle(reader.ScalarStyle) || HasStringTag(reader))
        {
            return isKey ? reader.GetKeyString() : reader.ScalarValue ?? string.Empty;
        }

        if (reader.Tag is null && TryResolvePlainObjectFast(reader, isKey, out var resolved))
        {
            return resolved;
        }

        var text = reader.ScalarValue.AsSpan();
        if (IsNull(text))
        {
            return null;
        }

        if (TryParseBool(text, out var boolean))
        {
            return boolean;
        }

        if (TryParseInt64(text, out var integer))
        {
            return integer;
        }

        if (TryParseUInt64(text, out var unsignedInteger))
        {
            return unsignedInteger;
        }

        // An integer beyond the range of ulong keeps its exact value: a double would round it, and two distinct keys
        // could then be equal
        if (TryParseBigInteger(text, out var bigInteger))
        {
            return bigInteger;
        }

        if (TryParseDouble(text, out var floating))
        {
            return floating;
        }

        return reader.ScalarValue ?? string.Empty;
    }

    /// <summary>Formats a binary floating-point value as a YAML float.</summary>
    /// <remarks>
    /// .NET spells the special values "Infinity" and "NaN", which are strings in YAML, writes negative zero as "-0",
    /// which is the integer 0, and writes a whole number without a fraction, which is an integer too.
    /// </remarks>
    internal static string FormatFloatingPoint(double value)
    {
        return value switch
        {
            double.PositiveInfinity => ".inf",
            double.NegativeInfinity => "-.inf",
            _ when double.IsNaN(value) => ".nan",
            0 when double.IsNegative(value) => "-0.0",
            _ => EnsureFraction(value.ToString("R", CultureInfo.InvariantCulture)),
        };
    }

    /// <inheritdoc cref="FormatFloatingPoint(double)"/>
    internal static string FormatFloatingPoint(float value)
    {
        return float.IsFinite(value) && !(value == 0 && float.IsNegative(value))
            ? EnsureFraction(value.ToString("R", CultureInfo.InvariantCulture))
            : FormatFloatingPoint((double)value);
    }

    /// <inheritdoc cref="FormatFloatingPoint(double)"/>
    internal static string FormatFloatingPoint(Half value)
    {
        return Half.IsFinite(value) && !(value == Half.Zero && Half.IsNegative(value))
            ? EnsureFraction(value.ToString(CultureInfo.InvariantCulture))
            : FormatFloatingPoint((double)value);
    }

    private static string EnsureFraction(string value)
        => value.AsSpan().IndexOfAny('.', 'E', 'e') < 0 ? value + ".0" : value;

    /// <summary>Determines whether a plain scalar with this text resolves to a type other than a string under the schema.</summary>
    /// <remarks>
    /// This covers the spellings the span-based parsers reject, such as an integer beyond the range of <see cref="ulong"/>,
    /// or the booleans and timestamps of the extended schema.
    /// </remarks>
    internal static bool ResolvesToNonString(ReadOnlySpan<char> value, YamlSchemaKind schemaKind)
    {
        // Every non-string rule of the built-in schemas matches an empty scalar or starts with one of these characters,
        // which avoids evaluating the rules for most strings.
        if (schemaKind is YamlSchemaKind.Failsafe || (value.Length > 0 && !char.IsAsciiDigit(value[0]) && "+-.~<nNtTfFyYoO".IndexOf(value[0], StringComparison.Ordinal) < 0))
        {
            return false;
        }

        // The only non-string rules of the built-in schemas that match a scalar starting with a letter are the null
        // and boolean words, so the rules are not evaluated for any other word, such as "name" or "type".
        if (value.Length > 0 && char.IsAsciiLetter(value[0]) && !IsSchemaKeyword(value))
        {
            return false;
        }

        // The non-string values of the core and JSON schemas, numbers, booleans and null, contain no whitespace: the rules
        // are not evaluated for a sentence or an address that starts with a digit
        if (schemaKind is YamlSchemaKind.Core or YamlSchemaKind.Json && value.ContainsAny(' ', '\t', '\n'))
        {
            return false;
        }

        // The non-string values of the core and JSON schemas that do not start with a letter are '~' and the numbers, made of
        // digits, signs, '.', the exponent, the prefixes and digits of the bases, and the letters of ".inf" and ".nan": the
        // rules are not evaluated for a text with another character, such as "250m" or "--port=8080"
        if (schemaKind is YamlSchemaKind.Core or YamlSchemaKind.Json && value.Length > 0 && !char.IsAsciiLetter(value[0]) && value.ContainsAnyExcept(CoreNumberCharacters))
        {
            return false;
        }

        var scalar = new ScalarEvent(anchor: null, tag: null, value.ToString(), ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false);
        return GetSchema(schemaKind).TryParse(scalar, decodeValue: false, out var tag, out _) &&
               !string.Equals(tag, SchemaBase.StrShortTag, StringComparison.Ordinal);
    }

    /// <summary>Determines whether <paramref name="value"/> is one of the null or boolean words of a built-in schema.</summary>
    internal static bool IsSchemaKeyword(ReadOnlySpan<char> value)
    {
        return value switch
        {
            "null" or "Null" or "NULL" => true,
            "true" or "True" or "TRUE" or "false" or "False" or "FALSE" => true,
            "y" or "Y" or "yes" or "Yes" or "YES" or "on" or "On" or "ON" => true,
            "n" or "N" or "no" or "No" or "NO" or "off" or "Off" or "OFF" => true,
            _ => false,
        };
    }

    private static bool IsNull(ReadOnlySpan<char> value, ScalarStyle style) => IsPlainStyle(style) && IsNull(value);

    /// <remarks>The non-specific tag "!" also makes a scalar a string (YAML 1.2 §6.9.1).</remarks>
    private static bool HasStringTag(YamlReader reader)
    {
        if (reader.Tag is null)
        {
            return false;
        }

        if (reader.Tag == "!")
        {
            return true;
        }

        var schema = GetSchema(reader.Options.Schema);
        return string.Equals(schema.ShortenTag(reader.Tag), SchemaBase.StrShortTag, StringComparison.Ordinal);
    }

    private static bool HasBinaryTag(YamlReader reader) => reader.Tag is "tag:yaml.org,2002:binary" or "!!binary";

    private static bool IsNullTag(YamlReader reader)
        => reader.Tag is not null && string.Equals(GetSchema(reader.Options.Schema).ShortenTag(reader.Tag), JsonSchema.NullShortTag, StringComparison.Ordinal);

    /// <summary>Determines whether the scalar has an explicit <c>!!null</c>, <c>!!bool</c>, <c>!!int</c> or <c>!!float</c> tag that the schema in use defines.</summary>
    private static bool HasCoreScalarTag(YamlReader reader)
    {
        if (reader.Tag is null || reader.Options.Schema is YamlSchemaKind.Failsafe)
        {
            return false;
        }

        var shortTag = GetSchema(reader.Options.Schema).ShortenTag(reader.Tag);
        return shortTag is JsonSchema.NullShortTag or JsonSchema.BoolShortTag or JsonSchema.IntShortTag or JsonSchema.FloatShortTag;
    }

    private static bool IsPlainStyle(ScalarStyle style) => style is ScalarStyle.Any or ScalarStyle.Plain;

    private static bool TryResolveSchemaScalar(YamlReader reader, out string? defaultTag, out object? value)
    {
        var schema = GetSchema(reader.Options.Schema);
        var scalar = CreateScalar(reader);
        if (reader.Tag is not null)
        {
            var shortTag = schema.ShortenTag(reader.Tag);
            if (shortTag is not null)
            {
                if (TryResolveExplicitTag(schema, shortTag, scalar, out value))
                {
                    defaultTag = shortTag;
                    return true;
                }

                defaultTag = shortTag;
                value = null;
                return false;
            }
        }

        return schema.TryParse(scalar, true, out defaultTag, out value);
    }

    private static bool TryResolveExplicitTag(FailsafeSchema schema, string shortTag, ScalarEvent scalar, out object? value)
    {
        if (string.Equals(shortTag, SchemaBase.StrShortTag, StringComparison.Ordinal))
        {
            value = scalar.Value;
            return true;
        }

        var plainScalar = IsPlainStyle(scalar.Style)
            ? scalar
            : new ScalarEvent(
                scalar.Anchor,
                scalar.Tag,
                scalar.Value,
                ScalarStyle.Plain,
                scalar.IsPlainImplicit,
                scalar.IsQuotedImplicit,
                scalar.Start,
                scalar.End);

        if (schema.TryParse(plainScalar, true, out var resolvedTag, out value) && string.Equals(resolvedTag, shortTag, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(shortTag, JsonSchema.FloatShortTag, StringComparison.Ordinal) && schema is JsonSchema)
        {
            // An explicit float tag also accepts integer spellings; implicit resolution tries integer rules first.
            if (schema.TryParse(plainScalar, typeof(double), out value) ||
                (schema is ExtendedSchema && CoreSchema.Instance.TryParse(plainScalar, typeof(double), out value)))
            {
                return true;
            }

            // The JSON schema defines these canonical float values, but does not resolve them implicitly.
            value = scalar.Value switch
            {
                ".inf" => double.PositiveInfinity,
                "-.inf" => double.NegativeInfinity,
                ".nan" => double.NaN,
                _ => null,
            };
            if (value is not null)
            {
                return true;
            }
        }

        if (string.Equals(shortTag, JsonSchema.NullShortTag, StringComparison.Ordinal) && IsNull(scalar.Value.AsSpan()))
        {
            value = null;
            return true;
        }

        value = null;
        return false;
    }

    private static ScalarEvent CreateScalar(YamlReader reader)
        => new(
            reader.Anchor,
            reader.Tag,
            reader.ScalarValue ?? string.Empty,
            reader.ScalarStyle,
            isPlainImplicit: IsPlainStyle(reader.ScalarStyle),
            isQuotedImplicit: !IsPlainStyle(reader.ScalarStyle),
            reader.Start,
            reader.End);

    private static FailsafeSchema GetSchema(YamlSchemaKind schemaKind)
        => schemaKind switch
        {
            YamlSchemaKind.Json => JsonSchema,
            YamlSchemaKind.Failsafe => FailsafeSchema,
            YamlSchemaKind.Extended => ExtendedSchema,
            _ => CoreSchema.Instance,
        };

    private static bool IsIntegral(object? value) => value is int or long or ulong or System.Numerics.BigInteger;

    private static bool TryConvertToInt64(object? value, out long result)
    {
        switch (value)
        {
            case int intValue:
                result = intValue;
                return true;
            case long longValue:
                result = longValue;
                return true;
            case ulong ulongValue when ulongValue <= (ulong)long.MaxValue:
                result = (long)ulongValue;
                return true;
            default:
                result = default;
                return false;
        }
    }

    private static bool TryConvertToUInt64(object? value, out ulong result)
    {
        switch (value)
        {
            case int intValue when intValue >= 0:
                result = (ulong)intValue;
                return true;
            case long longValue when longValue >= 0:
                result = (ulong)longValue;
                return true;
            case ulong ulongValue:
                result = ulongValue;
                return true;
            default:
                result = default;
                return false;
        }
    }

    private static bool TryConvertToDouble(object? value, out double result)
    {
        switch (value)
        {
            case int intValue:
                result = intValue;
                return true;
            case long longValue:
                result = longValue;
                return true;
            case ulong ulongValue:
                result = ulongValue;
                return true;
            case float floatValue:
                result = floatValue;
                return true;
            case double doubleValue:
                result = doubleValue;
                return true;
            case decimal decimalValue:
                result = (double)decimalValue;
                return true;
            case System.Numerics.BigInteger bigInteger:
                return TryConvertInteger(bigInteger, out result);
            default:
                result = default;
                return false;
        }
    }

    // 2^96, the first integer beyond the range of decimal
    private const double DecimalRangeEnd = 79228162514264337593543950336d;

    private static bool TryConvertToDecimal(object? value, out decimal result)
    {
        switch (value)
        {
            case int intValue:
                result = intValue;
                return true;
            case long longValue:
                result = longValue;
                return true;
            case ulong ulongValue:
                result = ulongValue;
                return true;
            case float floatValue when Math.Abs((double)floatValue) < DecimalRangeEnd:
                result = (decimal)floatValue;
                return true;
            case double doubleValue when Math.Abs(doubleValue) < DecimalRangeEnd:
                result = (decimal)doubleValue;
                return true;
            case decimal decimalValue:
                result = decimalValue;
                return true;
            case System.Numerics.BigInteger bigInteger when bigInteger >= (System.Numerics.BigInteger)decimal.MinValue && bigInteger <= (System.Numerics.BigInteger)decimal.MaxValue:
                result = (decimal)bigInteger;
                return true;
            default:
                result = default;
                return false;
        }
    }

    /// <remarks>
    /// Only YAML white space (space and tab) is removed: any other character, such as a no-break space, is content.
    /// </remarks>
    private static ReadOnlySpan<char> Trim(ReadOnlySpan<char> value) => value.Trim(" \t");

    /// <remarks>
    /// A number starts with a digit or a dot, optionally after a sign. This excludes the names .NET accepts for
    /// special values, such as "NaN" or "Infinity", and the leading white space of its number styles.
    /// </remarks>
    private static bool IsNumberLike(ReadOnlySpan<char> value)
    {
        if (value.Length > 0 && value[0] is '+' or '-')
        {
            value = value.Slice(1);
        }

        return value.Length > 0 && (char.IsAsciiDigit(value[0]) || value[0] == '.');
    }

    // The characters of a number before its last separator, and the ones after it
    private static readonly SearchValues<char> SeparatedDigits = SearchValues.Create("0123456789._");
    private static readonly SearchValues<char> SeparatedNumberCharacters = SearchValues.Create("0123456789._eE+-");

    /// <summary>Removes the underscores of a number. Returns <see langword="false"/> when one of them is not a digit separator.</summary>
    /// <remarks>
    /// The separators are the ones of YAML 1.1 (https://yaml.org/type/int.html and https://yaml.org/type/float.html), which
    /// the extended schema resolves: any number of underscores after the first digit, or after a base prefix such as in
    /// "0x_0A_74_AE". An underscore before the digits ("_1", "-_1"), in a base prefix ("0_x1") or in an exponent ("1e_2")
    /// is not a separator.
    /// </remarks>
    private static bool TryRemoveSeparators(ref ReadOnlySpan<char> value)
    {
        var last = value.LastIndexOf('_');
        if (last < 0)
            return true;

        var start = value[0] is '+' or '-' ? 1 : 0;
        if (value[start..] is not ['0', 'x' or 'o' or 'b', ..])
        {
            if (last <= start || value[start] == '_' || value[start..last].ContainsAnyExcept(SeparatedDigits) || value[last..].ContainsAnyExcept(SeparatedNumberCharacters))
                return false;
        }

        value = value.ToString().Replace("_", "", StringComparison.Ordinal).AsSpan();
        return true;
    }

    private static bool TryApplySignedMagnitude(ulong magnitude, int sign, out long result)
    {
        if (sign >= 0)
        {
            if (magnitude > (ulong)long.MaxValue)
            {
                result = default;
                return false;
            }

            result = (long)magnitude;
            return true;
        }

        var maxNegativeMagnitude = (ulong)long.MaxValue + 1;
        if (magnitude > maxNegativeMagnitude)
        {
            result = default;
            return false;
        }

        if (magnitude == maxNegativeMagnitude)
        {
            result = long.MinValue;
            return true;
        }

        result = -(long)magnitude;
        return true;
    }

    /// <summary>
    /// Parses a YAML integer scalar of any magnitude, with the forms that <see cref="TryParseInt64(ReadOnlySpan{char}, out long)"/>
    /// accepts: a sign, the base prefixes (<c>0x</c>, <c>0o</c>, <c>0b</c>) and underscores.
    /// </summary>
    internal static bool TryParseBigInteger(ReadOnlySpan<char> value, out System.Numerics.BigInteger result)
    {
        result = default;
        value = Trim(value);
        return TryRemoveSeparators(ref value) && TryParseTrimmedBigInteger(value, out result);
    }

    // The value has no separators anymore. The white space that they were next to, as in "0x1 _", is not trimmed: it is not
    // around the scalar.
    private static bool TryParseTrimmedBigInteger(ReadOnlySpan<char> value, out System.Numerics.BigInteger result)
    {
        result = default;
        var negative = false;
        if (value.Length > 0 && value[0] is '+' or '-')
        {
            negative = value[0] == '-';
            value = value[1..];
        }

        if (value.Length == 0)
            return false;

        var numberBase = 10;
        if (value.Length >= 2 && value[0] == '0' && value[1] is 'x' or 'o' or 'b')
        {
            numberBase = value[1] switch
            {
                'x' => 16,
                'o' => 8,
                _ => 2,
            };

            value = value[2..];
            if (value.Length == 0)
                return false;
        }

        System.Numerics.BigInteger magnitude;
        if (numberBase == 10)
        {
            if (!System.Numerics.BigInteger.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out magnitude))
                return false;
        }
        else
        {
            var bitsPerDigit = numberBase switch
            {
                16 => 4,
                8 => 3,
                _ => 1,
            };

            if (!TryParsePowerOfTwoBase(value, bitsPerDigit, out magnitude))
                return false;
        }

        result = negative ? -magnitude : magnitude;
        return true;
    }

    // Each digit is a fixed number of bits, so the bytes of the integer are filled from its last digit, and the integer is
    // created once: the time is linear in the number of digits
    private static bool TryParsePowerOfTwoBase(ReadOnlySpan<char> digits, int bitsPerDigit, out System.Numerics.BigInteger result)
    {
        result = default;
        var byteCount = (((long)digits.Length * bitsPerDigit) + 7) / 8;

        // The length of a big integer is limited to 2^31 - 1 bits
        if (byteCount > int.MaxValue / 8)
            return false;

        var buffer = ArrayPool<byte>.Shared.Rent((int)byteCount);
        try
        {
            var written = 0;
            var pending = 0;
            var pendingBits = 0;
            for (var i = digits.Length - 1; i >= 0; i--)
            {
                var digit = HexDigit(digits[i]);
                if (digit >= 1 << bitsPerDigit)
                    return false;

                pending |= digit << pendingBits;
                pendingBits += bitsPerDigit;
                if (pendingBits >= 8)
                {
                    buffer[written++] = (byte)pending;
                    pending >>= 8;
                    pendingBits -= 8;
                }
            }

            if (pendingBits > 0)
            {
                buffer[written++] = (byte)pending;
            }

            result = new System.Numerics.BigInteger(buffer.AsSpan(0, written), isUnsigned: true);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static int HexDigit(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => int.MaxValue,
    };

    private static bool TryParseUInt64Base(ReadOnlySpan<char> value, int numberBase, out ulong result)
    {
        if (value.Length == 0)
        {
            result = default;
            return false;
        }

        ulong accumulator = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            int digit;
            if (c is >= '0' and <= '9')
            {
                digit = c - '0';
            }
            else if (c is >= 'a' and <= 'f')
            {
                digit = 10 + (c - 'a');
            }
            else if (c is >= 'A' and <= 'F')
            {
                digit = 10 + (c - 'A');
            }
            else
            {
                result = default;
                return false;
            }

            if (digit >= numberBase)
            {
                result = default;
                return false;
            }

            // The value can exceed ulong.MaxValue, and this method must report that as a failed parse
            // instead of throwing, so the overflow is detected before the multiplication happens.
            var radix = (ulong)numberBase;
            if (accumulator > (ulong.MaxValue - (ulong)digit) / radix)
            {
                result = default;
                return false;
            }

            accumulator = (accumulator * radix) + (ulong)digit;
        }

        result = accumulator;
        return true;
    }
}
