namespace Meziantou.Framework.Json.Internals;

/// <summary>Compares numbers written as text, such as <c>9007199254740993</c> or <c>1.5e-3</c>, without rounding them.</summary>
internal static class JsonNumberComparer
{
    /// <summary>Compares two numbers written in UTF-8.</summary>
    /// <param name="left">The first number.</param>
    /// <param name="right">The second number.</param>
    /// <param name="result">A negative number, zero or a positive number, as <see cref="IComparable.CompareTo(object)"/> does.</param>
    /// <returns>
    /// <see langword="false"/> when a text is not a number: an optional minus sign, digits, optionally a fraction and an
    /// exponent. Leading zeros and an uppercase <c>E</c> are accepted, so the text of a .NET number also compares.
    /// </returns>
    public static bool TryCompare(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, out int result)
    {
        if (left.SequenceEqual(right))
        {
            result = 0;
            return Number.TryParse(left, out _);
        }

        if (!Number.TryParse(left, out var leftNumber) || !Number.TryParse(right, out var rightNumber))
        {
            result = 0;
            return false;
        }

        result = Compare(leftNumber, rightNumber);
        return true;
    }

    private static int Compare(in Number left, in Number right)
    {
        var leftSign = left.Sign;
        var rightSign = right.Sign;
        if (leftSign != rightSign)
            return leftSign.CompareTo(rightSign);

        if (leftSign is 0)
            return 0;

        var magnitude = Number.CompareExponents(left, right);
        if (magnitude is 0)
        {
            magnitude = CompareDigits(left, right);
        }

        return leftSign * magnitude;
    }

    // Both numbers have the same exponent, so the digit sequences compare like decimal fractions 0.d1d2...
    private static int CompareDigits(in Number left, in Number right)
    {
        var shared = Math.Min(left.DigitCount, right.DigitCount);
        for (var i = 0; i < shared; i++)
        {
            var comparison = left.GetDigit(i).CompareTo(right.GetDigit(i));
            if (comparison is not 0)
                return comparison;
        }

        // The significant digits have no trailing zero, so the longer sequence is the larger number
        return left.DigitCount.CompareTo(right.DigitCount);
    }

    /// <summary>A number written as <c>0.d1d2...dn × 10^Exponent</c>, where d1 and dn are not zero.</summary>
    private readonly ref struct Number
    {
        private readonly ReadOnlySpan<byte> _integer;
        private readonly ReadOnlySpan<byte> _fraction;
        private readonly int _firstDigit;

        // The exponent is the one the text has, plus a shift that depends on where the first significant digit is. The
        // exponent of the text can have any number of digits, so it is not converted to a number.
        private readonly ReadOnlySpan<byte> _exponentDigits;
        private readonly int _exponentSign;
        private readonly long _exponentShift;

        private Number(bool isNegative, ReadOnlySpan<byte> integer, ReadOnlySpan<byte> fraction, int firstDigit, int digitCount, ReadOnlySpan<byte> exponentDigits, bool isExponentNegative)
        {
            IsNegative = isNegative;
            _integer = integer;
            _fraction = fraction;
            _firstDigit = firstDigit;
            DigitCount = digitCount;
            _exponentDigits = exponentDigits.TrimStart((byte)'0');
            _exponentSign = isExponentNegative ? -1 : 1;
            _exponentShift = (long)integer.Length - firstDigit;
        }

        public bool IsNegative { get; }

        /// <summary>Gets the number of significant digits, zero for the number zero.</summary>
        public int DigitCount { get; }

        public int Sign => DigitCount is 0 ? 0 : IsNegative ? -1 : 1;

        /// <summary>Compares the exponents of two numbers, in a time proportional to their lengths.</summary>
        public static int CompareExponents(in Number left, in Number right)
        {
            // Computes the difference of the exponents of the texts from the most significant digit. A digit changes the
            // difference by at most 18, so once it is that far from 0, the next digits only move it further away. The limit
            // is also above any difference of the shifts, which are lengths of texts.
            const long Limit = 1_000_000_000_000;
            var length = Math.Max(left._exponentDigits.Length, right._exponentDigits.Length);
            long difference = 0;
            for (var i = 0; i < length; i++)
            {
                difference = (difference * 10) + left.GetExponentDigit(i, length) - right.GetExponentDigit(i, length);
                if (Math.Abs(difference) > Limit)
                    return Math.Sign(difference);
            }

            return Math.Sign(difference + left._exponentShift - right._exponentShift);
        }

        // Gets a signed digit of the exponent, as if it had leading zeros up to the length
        private int GetExponentDigit(int index, int length)
        {
            index -= length - _exponentDigits.Length;
            return index < 0 ? 0 : _exponentSign * (_exponentDigits[index] - '0');
        }

        /// <summary>Gets a significant digit, as an ASCII character.</summary>
        public byte GetDigit(int index)
        {
            index += _firstDigit;
            return index < _integer.Length ? _integer[index] : _fraction[index - _integer.Length];
        }

        public static bool TryParse(ReadOnlySpan<byte> text, out Number result)
        {
            result = default;
            var position = 0;
            var isNegative = false;
            if (position < text.Length && text[position] is (byte)'-')
            {
                isNegative = true;
                position++;
            }

            var integer = ReadDigits(text, ref position);
            if (integer.IsEmpty)
                return false;

            var fraction = ReadOnlySpan<byte>.Empty;
            if (position < text.Length && text[position] is (byte)'.')
            {
                position++;
                fraction = ReadDigits(text, ref position);
                if (fraction.IsEmpty)
                    return false;
            }

            var exponentDigits = ReadOnlySpan<byte>.Empty;
            var isExponentNegative = false;
            if (position < text.Length && text[position] is (byte)'e' or (byte)'E')
            {
                position++;
                if (position < text.Length && text[position] is (byte)'+' or (byte)'-')
                {
                    isExponentNegative = text[position] is (byte)'-';
                    position++;
                }

                exponentDigits = ReadDigits(text, ref position);
                if (exponentDigits.IsEmpty)
                    return false;
            }

            if (position != text.Length)
                return false;

            // Skip the leading and trailing zeros of the digits, which run on from the integer part to the fraction
            var length = integer.Length + fraction.Length;
            var first = 0;
            while (first < length && GetDigit(integer, fraction, first) is (byte)'0')
            {
                first++;
            }

            var last = length;
            while (last > first && GetDigit(integer, fraction, last - 1) is (byte)'0')
            {
                last--;
            }

            result = new Number(isNegative, integer, fraction, first, last - first, exponentDigits, isExponentNegative);
            return true;
        }

        private static byte GetDigit(ReadOnlySpan<byte> integer, ReadOnlySpan<byte> fraction, int index)
        {
            return index < integer.Length ? integer[index] : fraction[index - integer.Length];
        }

        private static ReadOnlySpan<byte> ReadDigits(ReadOnlySpan<byte> text, scoped ref int position)
        {
            var start = position;
            while (position < text.Length && text[position] is >= (byte)'0' and <= (byte)'9')
            {
                position++;
            }

            return text[start..position];
        }
    }
}
