using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Meziantou.Framework.Toml.Helpers;

// Validates and parses the integers and floats of TOML from UTF-8 text
internal static class TomlNumberParser
{
    public static bool TryParse(ReadOnlySpan<byte> text, out Utf8TomlTokenType type, out Utf8TomlTokenFlags flags, out long data, [NotNullWhen(false)] out string? error)
    {
        type = Utf8TomlTokenType.Integer;
        flags = Utf8TomlTokenFlags.None;
        data = 0;
        error = null;

        var i = 0;
        var hasSign = false;
        var negative = false;
        if (text[0] is (byte)'+' or (byte)'-')
        {
            hasSign = true;
            negative = text[0] == '-';
            i = 1;
        }

        if (i >= text.Length || !IsDigit(text[i]))
        {
            error = $"Invalid number `{TomlErrorText.ToPrintable(text)}`";
            return false;
        }

        if (!hasSign && text[i] == '0' && i + 1 < text.Length && text[i + 1] is (byte)'x' or (byte)'X' or (byte)'o' or (byte)'O' or (byte)'b' or (byte)'B')
        {
            return TryParsePrefixedInteger(text, out flags, out data, out error);
        }

        // Integer part: no leading zero, underscores between digits
        var intStart = i;
        if (!TryReadDigits(text, ref i, ref flags, out var intDigits))
        {
            error = $"Invalid underscore in the number `{TomlErrorText.ToPrintable(text)}`: an underscore must be between two digits";
            return false;
        }

        var hasInvalidLeadingZero = text[intStart] == '0' && intDigits > 1;
        var isFloat = false;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            if (i >= text.Length || !IsDigit(text[i]))
            {
                error = $"Invalid float `{TomlErrorText.ToPrintable(text)}`: expecting at least one digit after the float dot .";
                return false;
            }

            if (!TryReadDigits(text, ref i, ref flags, out _))
            {
                error = $"Invalid underscore in the number `{TomlErrorText.ToPrintable(text)}`: an underscore must be between two digits";
                return false;
            }

            isFloat = true;
        }

        if (i < text.Length && text[i] is (byte)'e' or (byte)'E')
        {
            i++;
            if (i < text.Length && text[i] is (byte)'+' or (byte)'-')
            {
                i++;
            }

            if (i >= text.Length || !IsDigit(text[i]))
            {
                error = $"Invalid float `{TomlErrorText.ToPrintable(text)}`: expecting at least one digit after the exponent";
                return false;
            }

            if (!TryReadDigits(text, ref i, ref flags, out _))
            {
                error = $"Invalid underscore in the number `{TomlErrorText.ToPrintable(text)}`: an underscore must be between two digits";
                return false;
            }

            isFloat = true;
        }

        if (i != text.Length)
        {
            error = $"Invalid number `{TomlErrorText.ToPrintable(text)}`";
            return false;
        }

        if (hasInvalidLeadingZero)
        {
            error = $"Invalid leading zero in the {(isFloat ? "float" : "integer")} `{TomlErrorText.ToPrintable(text)}`";
            return false;
        }

        if (isFloat)
        {
            type = Utf8TomlTokenType.Float;
            if (!TryParseDouble(text, flags, out var value))
            {
                error = $"Unable to parse floating point `{TomlErrorText.ToPrintable(text)}`";
                return false;
            }

            if (double.IsInfinity(value))
            {
                error = $"The float `{TomlErrorText.ToPrintable(text)}` is outside the range of a 64-bit floating-point number";
                return false;
            }

            data = BitConverter.DoubleToInt64Bits(value);
            return true;
        }

        ulong accumulator = 0;
        for (var j = intStart; j < text.Length; j++)
        {
            var b = text[j];
            if (b == '_')
            {
                continue;
            }

            var digit = (ulong)(b - '0');
            if (accumulator > (ulong.MaxValue - digit) / 10)
            {
                return OutOfRange(text, out error);
            }

            accumulator = (accumulator * 10) + digit;
        }

        if (negative)
        {
            if (accumulator > 0x8000_0000_0000_0000UL)
            {
                return OutOfRange(text, out error);
            }

            data = unchecked(-(long)accumulator);
            return true;
        }

        if (accumulator > long.MaxValue)
        {
            return OutOfRange(text, out error);
        }

        data = (long)accumulator;
        return true;
    }

    // The exact powers of ten of a double
    private static readonly double[] PowersOfTen = [1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22];

    private const int MaxExactPowerOfTen = 22;

    // The largest number of digits whose integer, smaller than 2^53, is always an exact double
    public const int MaxExactDigits = 15;

    // The digits are an integer smaller than 2^53 and the power of ten is exact, so one division gives the correctly rounded value,
    // the same as double.Parse (Clinger's fast path)
    public static double CreateExactDouble(long digits, int fractionDigits, bool negative)
    {
        var result = (double)digits;
        if (fractionDigits > 0)
        {
            result /= PowersOfTen[fractionDigits];
        }

        return negative ? -result : result;
    }

    // A decimal such as 30.5, -0.25 or 5e+22: at most 15 digits, and a power of ten that is an exact double. Other numbers return false.
    private static bool TryParseShortDecimal(ReadOnlySpan<byte> text, out double value)
    {
        value = 0;
        var i = 0;
        var negative = false;
        if (text.Length > 0 && text[0] is (byte)'+' or (byte)'-')
        {
            negative = text[0] == '-';
            i = 1;
        }

        long mantissa = 0;
        var digitCount = 0;
        var fractionDigits = -1;
        var exponent = 0;
        for (; i < text.Length; i++)
        {
            var b = text[i];
            if (b is (byte)'e' or (byte)'E' && digitCount > 0)
            {
                if (!TryReadShortExponent(text[(i + 1)..], out exponent))
                {
                    return false;
                }

                break;
            }

            if (b == '.' && fractionDigits < 0)
            {
                fractionDigits = 0;
                continue;
            }

            var digit = (uint)(b - '0');
            if (digit > 9 || digitCount == MaxExactDigits)
            {
                return false;
            }

            mantissa = (mantissa * 10) + digit;
            digitCount++;
            if (fractionDigits >= 0)
            {
                fractionDigits++;
            }
        }

        if (digitCount == 0)
        {
            return false;
        }

        // One multiplication or division of two exact doubles gives the correctly rounded value
        exponent -= Math.Max(fractionDigits, 0);
        if (exponent > 0)
        {
            if (exponent > MaxExactPowerOfTen)
            {
                return false;
            }

            value = mantissa * PowersOfTen[exponent];
            value = negative ? -value : value;
            return true;
        }

        if (exponent < -MaxExactPowerOfTen)
        {
            return false;
        }

        value = CreateExactDouble(mantissa, -exponent, negative);
        return true;
    }

    // The digits of an exponent, with an optional sign: at most two of them
    private static bool TryReadShortExponent(ReadOnlySpan<byte> text, out int exponent)
    {
        exponent = 0;
        var negative = false;
        if (text.Length > 0 && text[0] is (byte)'+' or (byte)'-')
        {
            negative = text[0] == '-';
            text = text[1..];
        }

        if (text.Length is 0 or > 2)
        {
            return false;
        }

        foreach (var b in text)
        {
            if (!IsDigit(b))
            {
                return false;
            }

            exponent = (exponent * 10) + (b - '0');
        }

        exponent = negative ? -exponent : exponent;
        return true;
    }

    public static bool TryParseDouble(ReadOnlySpan<byte> text, Utf8TomlTokenFlags flags, out double value)
    {
        if ((flags & Utf8TomlTokenFlags.HasUnderscores) == Utf8TomlTokenFlags.None)
        {
            return TryParseShortDecimal(text, out value) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        byte[]? rented = null;
        var buffer = text.Length <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(text.Length));
        try
        {
            var length = RemoveUnderscores(text, buffer);
            return double.TryParse(buffer[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, text.Length);
            }
        }
    }

    public static bool TryParseDecimal(ReadOnlySpan<byte> text, Utf8TomlTokenFlags flags, out decimal value)
    {
        if ((flags & (Utf8TomlTokenFlags.SpecialFloat | Utf8TomlTokenFlags.Hexadecimal | Utf8TomlTokenFlags.Octal | Utf8TomlTokenFlags.Binary)) != Utf8TomlTokenFlags.None)
        {
            value = 0;
            return false;
        }

        if ((flags & Utf8TomlTokenFlags.HasUnderscores) == Utf8TomlTokenFlags.None)
        {
            return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        byte[]? rented = null;
        var buffer = text.Length <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(text.Length));
        try
        {
            var length = RemoveUnderscores(text, buffer);
            return decimal.TryParse(buffer[..length], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, text.Length);
            }
        }
    }

    private static int RemoveUnderscores(ReadOnlySpan<byte> text, Span<byte> destination)
    {
        var length = 0;
        foreach (var b in text)
        {
            if (b != '_')
            {
                destination[length++] = b;
            }
        }

        return length;
    }

    private static bool OutOfRange(ReadOnlySpan<byte> text, out string error)
    {
        error = $"The integer `{TomlErrorText.ToPrintable(text)}` is outside the range of a 64-bit signed integer";
        return false;
    }

    // Reads digits separated by single underscores. i is on a digit.
    private static bool TryReadDigits(ReadOnlySpan<byte> text, ref int i, ref Utf8TomlTokenFlags flags, out int digitCount)
    {
        digitCount = 0;
        var lastWasDigit = false;
        while (i < text.Length)
        {
            var b = text[i];
            if (IsDigit(b))
            {
                lastWasDigit = true;
                digitCount++;
            }
            else if (b == '_')
            {
                if (!lastWasDigit || i + 1 >= text.Length || !IsDigit(text[i + 1]))
                {
                    return false;
                }

                flags |= Utf8TomlTokenFlags.HasUnderscores;
                lastWasDigit = false;
            }
            else
            {
                break;
            }

            i++;
        }

        return true;
    }

    private static bool TryParsePrefixedInteger(ReadOnlySpan<byte> text, out Utf8TomlTokenFlags flags, out long data, [NotNullWhen(false)] out string? error)
    {
        flags = Utf8TomlTokenFlags.None;
        data = 0;
        string name;
        string prefix;
        string range;
        int shift;
        switch (text[1])
        {
            case (byte)'x':
                (name, prefix, range, shift, flags) = ("hexadecimal", "0x", "[0-9a-fA-F]", 4, Utf8TomlTokenFlags.Hexadecimal);
                break;
            case (byte)'o':
                (name, prefix, range, shift, flags) = ("octal", "0o", "[0-7]", 3, Utf8TomlTokenFlags.Octal);
                break;
            case (byte)'b':
                (name, prefix, range, shift, flags) = ("binary", "0b", "0 or 1", 1, Utf8TomlTokenFlags.Binary);
                break;
            case (byte)'X':
                error = "Invalid capital X for hexadecimal. Use `x` instead.";
                return false;
            case (byte)'O':
                error = "Invalid capital O for octal. Use `o` instead.";
                return false;
            default:
                error = "Invalid capital B for binary. Use `b` instead.";
                return false;
        }

        var radix = 1 << shift;
        ulong value = 0;
        var hasDigit = false;
        var lastWasDigit = false;
        for (var i = 2; i < text.Length; i++)
        {
            var b = text[i];
            if (b == '_')
            {
                if (!lastWasDigit)
                {
                    error = $"Invalid underscore in the {name} integer `{TomlErrorText.ToPrintable(text)}`: an underscore must be between two digits";
                    return false;
                }

                flags |= Utf8TomlTokenFlags.HasUnderscores;
                lastWasDigit = false;
                continue;
            }

            var digit = Utf8TomlReader.HexDigitValue(b);
            if (digit < 0 || digit >= radix)
            {
                error = $"Invalid {name} integer `{TomlErrorText.ToPrintable(text)}`. Expecting only {range} after {prefix}";
                return false;
            }

            // Leading zeros are allowed, so only the value is limited, not the number of digits
            if (value > ((ulong)long.MaxValue >> shift))
            {
                error = $"The {name} integer is greater than the maximum 64-bit signed integer ({long.MaxValue})";
                return false;
            }

            value = (value << shift) | (uint)digit;
            hasDigit = true;
            lastWasDigit = true;
        }

        if (!hasDigit)
        {
            error = $"Invalid {name} integer. Expecting at least one {range} after {prefix}";
            return false;
        }

        if (!lastWasDigit)
        {
            error = $"Invalid {name} integer. Expecting a {range} after the last character";
            return false;
        }

        data = (long)value;
        error = null;
        return true;
    }

    private static bool IsDigit(byte b) => (uint)(b - '0') <= 9;
}
