using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// The properties of a number that the plural rules use (UTS #35, "Plural Operand Meanings"): its integer digits, its visible fraction digits and the exponent of its
/// compact notation. They describe the number as it is displayed: "1" and "1.0" have the same value, but English uses "1 day" and "1.0 days".
/// </summary>
/// <seealso cref="PluralRules.Select(in PluralOperands)"/>
[StructLayout(LayoutKind.Auto)]
public readonly record struct PluralOperands
{
    // The integer operands keep their last 18 digits (enough for the moduli of the rules, which are powers of ten) and whether they are larger

    /// <summary>Gets the integer digits of n (i), modulo 10^18.</summary>
    internal ulong I { get; init; }

    /// <summary>Gets whether i is 10^18 or more.</summary>
    internal bool IsLargeInteger { get; init; }

    /// <summary>Gets the number of visible fraction digits, with trailing zeros (v).</summary>
    internal int V { get; init; }

    /// <summary>Gets the number of visible fraction digits, without trailing zeros (w).</summary>
    internal int W { get; init; }

    /// <summary>Gets the visible fraction digits, with trailing zeros (f), modulo 10^18.</summary>
    internal ulong F { get; init; }

    /// <summary>Gets whether f is 10^18 or more.</summary>
    internal bool IsLargeF { get; init; }

    /// <summary>Gets the visible fraction digits, without trailing zeros (t), modulo 10^18.</summary>
    internal ulong T { get; init; }

    /// <summary>Gets whether t is 10^18 or more.</summary>
    internal bool IsLargeT { get; init; }

    /// <summary>Gets the exponent of the compact decimal or scientific notation (c and e, which are synonyms).</summary>
    internal int E { get; init; }

    /// <summary>Creates the operands of an integer.</summary>
    /// <param name="value">The number. Its sign is ignored.</param>
    /// <returns>The operands of the number.</returns>
    public static PluralOperands Create(long value)
    {
        const ulong Modulus = 1_000_000_000_000_000_000;

        var magnitude = value < 0 ? unchecked(0UL - (ulong)value) : (ulong)value;
        return new PluralOperands
        {
            I = magnitude % Modulus,
            IsLargeInteger = magnitude >= Modulus,
        };
    }

    /// <summary>Creates the operands of a decimal number. The trailing zeros of the number count: <c>1m</c> and <c>1.0m</c> have different operands.</summary>
    /// <param name="value">The number. Its sign is ignored.</param>
    /// <returns>The operands of the number.</returns>
    public static PluralOperands Create(decimal value)
    {
        // The longest text has a sign, 29 digits and a decimal separator
        Span<char> buffer = stackalloc char[32];
        if (!value.TryFormat(buffer, out var written, provider: CultureInfo.InvariantCulture) || !TryParse(buffer[..written], out var result))
            throw new UnreachableException();

        return result;
    }

    /// <summary>Parses a number written with the digits 0 to 9, as it is displayed but without group separators. See <see cref="TryParse"/> for the format.</summary>
    /// <param name="value">The text of the number.</param>
    /// <returns>The operands of the number.</returns>
    /// <exception cref="FormatException">The text is not a valid number.</exception>
    public static PluralOperands Parse(ReadOnlySpan<char> value)
    {
        if (!TryParse(value, out var result))
            throw new FormatException($"Invalid decimal number: '{value}'");

        return result;
    }

    /// <summary>Tries to parse a number written with the digits 0 to 9, as it is displayed but without group separators.</summary>
    /// <param name="value">
    /// The text of the number: an optional <c>-</c>, digits, an optional <c>.</c> followed by digits, and an optional exponent of a compact notation
    /// (<c>c</c> or <c>e</c>, followed by one to four digits). The trailing zeros of the fraction count: <c>1</c> and <c>1.0</c> have different operands.
    /// "1.2 million" is <c>1.2c6</c>: some languages use another form for it than for 1200000.
    /// </param>
    /// <param name="result">The operands of the number, or the ones of 0 when the text is not valid.</param>
    /// <returns><see langword="true"/> when the text is a valid number; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> value, out PluralOperands result)
    {
        result = default;
        if (value.StartsWith('-'))
        {
            value = value[1..];
        }

        var exponent = 0;
        var exponentIndex = value.IndexOfAny('c', 'e');
        if (exponentIndex >= 0)
        {
            var exponentText = value[(exponentIndex + 1)..];
            if (exponentText.IsEmpty || exponentText.Length > 4)
                return false;

            foreach (var c in exponentText)
            {
                if (!char.IsAsciiDigit(c))
                    return false;

                exponent = (exponent * 10) + (c - '0');
            }

            value = value[..exponentIndex];
        }

        var dot = value.IndexOf('.');
        var integerPart = dot < 0 ? value : value[..dot];
        var fractionPart = dot < 0 ? [] : value[(dot + 1)..];
        if (integerPart.IsEmpty || (dot >= 0 && fractionPart.IsEmpty))
            return false;

        foreach (var c in integerPart)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        foreach (var c in fractionPart)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        // Shift the decimal point by the exponent
        if (exponent > 0)
        {
            var digits = string.Concat(integerPart, fractionPart);
            var pointPosition = integerPart.Length + exponent;
            if (pointPosition >= digits.Length)
            {
                var shifted = digits + new string('0', pointPosition - digits.Length);
                integerPart = shifted;
                fractionPart = [];
            }
            else
            {
                integerPart = digits.AsSpan(0, pointPosition);
                fractionPart = digits.AsSpan(pointPosition);
            }
        }

        var (i, isLargeInteger) = ToInteger(integerPart);
        var trimmedFraction = fractionPart.TrimEnd('0');
        var (f, isLargeFraction) = ToInteger(fractionPart);
        var (t, isLargeTrimmedFraction) = ToInteger(trimmedFraction);
        result = new PluralOperands
        {
            I = i,
            IsLargeInteger = isLargeInteger,
            V = fractionPart.Length,
            W = trimmedFraction.Length,
            F = f,
            IsLargeF = isLargeFraction,
            T = t,
            IsLargeT = isLargeTrimmedFraction,
            E = exponent,
        };
        return true;

        static (ulong Value, bool IsLarge) ToInteger(ReadOnlySpan<char> digits)
        {
            var isLarge = digits.TrimStart('0').Length > 18;
            if (digits.Length > 18)
            {
                digits = digits[^18..];
            }

            ulong value = 0;
            foreach (var c in digits)
            {
                value = (value * 10) + (ulong)(c - '0');
            }

            return (value, isLarge);
        }
    }
}
