using System.Numerics;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The BigInt type (https://tc39.es/ecma262/#sec-numeric-types-bigint) and the conversions between BigInt values and the other types.</summary>
internal static class BigIntOperations
{
    /// <summary>
    /// The maximum number of bits of a BigInt value (<see cref="JsEngineOptions.MaxBigIntBitLength"/> of the engine of the
    /// current thread, 2^30 by default): larger results throw a RangeError.
    /// </summary>
    public static long MaxBitLength => JsEngine.Current?.Options.MaxBigIntBitLength ?? JsEngineOptions.DefaultMaxBigIntBitLength;

    /// <summary>Throws the RangeError of a result larger than <see cref="MaxBitLength"/>.</summary>
    public static BigInteger ThrowSizeExceeded() => ThrowHelper.ThrowRangeError<BigInteger>("Maximum BigInt size exceeded");

    /// <summary>
    /// Counts the work of an operation whose cost is proportional to the size of a value, and checks that a result of
    /// this size can be allocated: 1 unit for 64 bits.
    /// </summary>
    private static void CountWork(in BigInteger value, int factor = 1)
    {
        // The limit is at least 64 bits: a smaller value is not worth counting
        var bitLength = (long)value.GetBitLength();
        if (bitLength > JsEngineOptions.MinMaxBigIntBitLength)
        {
            CountWork(bitLength * factor);
        }
    }

    private static void CountWork(long bitLength)
    {
        JsEngine.EnsureCurrentCanAllocate(bitLength / 8);
        JsEngine.CountCurrentLongWork(bitLength / 64);
    }

    /// <summary>The value, or a RangeError when it has more than <see cref="MaxBitLength"/> bits.</summary>
    private static BigInteger CheckSize(BigInteger value)
    {
        // The limit is at least 64 bits: a smaller value is always valid
        var bitLength = (long)value.GetBitLength();
        if (bitLength > JsEngineOptions.MinMaxBigIntBitLength && bitLength > MaxBitLength)
            return ThrowSizeExceeded();

        return value;
    }

    /// <summary>
    /// The value of digits in a radix (2, 8, 10 or 16) without sign nor separators, or a RangeError when it has more than
    /// <see cref="MaxBitLength"/> bits. The size is checked before the digits are parsed: the cost of parsing decimal
    /// digits grows faster than their number.
    /// </summary>
    public static BigInteger Parse(ReadOnlySpan<char> digits, int radix)
    {
        var firstSignificant = digits.IndexOfAnyExcept('0');
        if (firstSignificant >= 0)
        {
            // The value has at least (n - 1) \u00D7 log2(radix) + 1 bits for n significant digits (3.32 < log2(10)). The margin
            // of one bit covers the negative values, whose bit length can be one less than the one of their magnitude.
            var bitsPerDigit = radix == 10 ? 3.32 : BitOperations.Log2((uint)radix);
            if ((digits.Length - firstSignificant - 1) * bitsPerDigit > MaxBitLength + 1)
                return ThrowSizeExceeded();
        }

        return CheckSize(BigIntAlgorithms.Parse(digits, radix));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Conversions
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The Number value of a BigInt value: the number closest to it (round half to even).</summary>
    public static double ToNumber(BigInteger value) => ToDouble(value, 0);

    /// <summary>The number closest to value \u00D7 2^binaryExponent (round half to even, \u00B1Infinity when it is too large).</summary>
    public static double ToDouble(BigInteger value, int binaryExponent)
    {
        if (value.IsZero)
            return 0;

        CountWork(value, 3);
        var negative = value.Sign < 0;
        var magnitude = negative ? BigInteger.Negate(value) : value;
        var bitLength = (long)magnitude.GetBitLength();

        // The weight of the most significant bit is 2^topExponent
        var topExponent = bitLength - 1 + binaryExponent;
        if (topExponent >= 1024)
            return negative ? double.NegativeInfinity : double.PositiveInfinity;

        // The number of significand bits: 53 for a normal number, fewer for a subnormal number
        var precision = topExponent >= -1022 ? 53 : topExponent + 1075;
        if (precision < 0)
            return negative ? -0.0 : 0.0;

        var shift = bitLength - precision;
        ulong significand;
        if (shift <= 0)
        {
            significand = (ulong)(magnitude << (int)-shift);
        }
        else
        {
            significand = (ulong)(magnitude >> (int)shift);
            var halfBit = !(magnitude >> (int)(shift - 1)).IsEven;
            if (halfBit)
            {
                var sticky = BigInteger.TrailingZeroCount(magnitude) < shift - 1;
                if (sticky || (significand & 1) != 0)
                {
                    significand++;
                }
            }
        }

        var result = Math.ScaleB(significand, (int)(binaryExponent + shift));
        return negative ? -result : result;
    }

    /// <summary>NumberToBigInt(number): a RangeError when the number is not an integer.</summary>
    public static BigInteger NumberToBigInt(double number)
    {
        var result = NumberToBigIntCompletion(number, out var value);
        ThrowCompletion.ThrowIfError(result);
        return value;
    }

    /// <summary>NumberToBigInt(number): the result is the <see cref="ThrowCompletion"/> of the RangeError when the number is not an integer, undefined otherwise.</summary>
    public static JsValue NumberToBigIntCompletion(double number, out BigInteger value)
    {
        if (!NumberBuiltins.IsIntegralNumber(number))
        {
            value = default;
            return ThrowHelper.ReturnRangeError($"The number {NumberFormatting.ToString(number)} cannot be converted to a BigInt because it is not an integer");
        }

        value = CheckSize(new BigInteger(number));
        return default;
    }

    /// <summary>ToBigInt(argument)</summary>
    public static BigInteger ToBigInt(JsValue value)
    {
        var result = PrimitiveToBigIntCompletion(JsOperations.ToPrimitive(value, JsOperations.PreferredType.Number), out var bigint);
        ThrowCompletion.ThrowIfError(result);
        return bigint;
    }

    /// <summary>ToBigInt(argument) of a primitive value: the result is the <see cref="ThrowCompletion"/> of the error, or undefined.</summary>
    public static JsValue PrimitiveToBigIntCompletion(JsValue primitive, out BigInteger value)
    {
        value = default;
        switch (primitive.Cell)
        {
            case JsBigInt bigint:
                value = bigint.Value;
                return default;
            case BooleanCell boolean:
                value = boolean.Value ? BigInteger.One : BigInteger.Zero;
                return default;
            case JsString str:
                if (JsOperations.StringToBigInt(str.ToString()) is not { } result)
                    return ThrowHelper.ReturnSyntaxError($"Cannot convert {str} to a BigInt");

                value = result;
                return default;
            case JsSymbol:
                return ThrowHelper.ReturnTypeError("Cannot convert a Symbol value to a BigInt");
            default:
                return ThrowHelper.ReturnTypeError($"Cannot convert {primitive} to a BigInt");
        }
    }

    /// <summary>ToBigInt64(argument)</summary>
    public static long ToBigInt64(JsValue value) => unchecked((long)ToBigUint64(value));

    /// <summary>ToBigUint64(argument)</summary>
    public static ulong ToBigUint64(JsValue value) => (ulong)BitwiseAnd(ToBigInt(value), ulong.MaxValue);

    /// <summary>BigInt::toString(x, radix)</summary>
    public static string ToString(BigInteger value, int radix) => BigIntAlgorithms.ToString(value, radix);

    /// <summary>BigInt.asIntN(bits, bigint) once the arguments are converted.</summary>
    public static BigInteger AsIntN(double bits, BigInteger value)
    {
        if (bits == 0)
            return BigInteger.Zero;

        // The value fits in the bits (two's complement)
        if ((long)value.GetBitLength() + 1 <= bits)
            return value;

        CountWork(value, 4);
        var n = (int)bits;
        var bytes = (long)n / 8;
        JsEngine.EnsureCurrentCanAllocate(bytes * 2);
        var modulus = BigInteger.One << n;
        JsEngine.EnsureCurrentCanAllocate(bytes * 2);
        var mask = modulus - 1;
        EnsureCanAllocateResult(value);
        var mod = value & mask;
        JsEngine.EnsureCurrentCanAllocate(bytes * 2);
        if (mod < modulus >> 1)
            return mod;

        JsEngine.EnsureCurrentCanAllocate(bytes * 2);
        return mod - modulus;
    }

    /// <summary>BigInt.asUintN(bits, bigint) once the arguments are converted.</summary>
    public static BigInteger AsUintN(double bits, BigInteger value)
    {
        if (bits == 0)
            return BigInteger.Zero;

        if (value.Sign >= 0 && (long)value.GetBitLength() <= bits)
            return value;

        // The result of a negative value has the given number of bits
        if (bits > MaxBitLength)
            return ThrowSizeExceeded();

        CountWork(value, 2);
        CountWork((long)bits * 3);
        var bytes = (long)bits / 8;
        JsEngine.EnsureCurrentCanAllocate(bytes * 2);
        var modulus = BigInteger.One << (int)bits;
        JsEngine.EnsureCurrentCanAllocate(bytes * 2);
        var mask = modulus - 1;
        EnsureCanAllocateResult(value, mask);
        return value & mask;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Operators (https://tc39.es/ecma262/#sec-numeric-types-bigint)
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>BigInt::unaryMinus(x)</summary>
    public static BigInteger UnaryMinus(BigInteger x)
    {
        CountWork(x);
        JsEngine.EnsureCurrentCanAllocate((long)x.GetBitLength() / 8);
        return -x;
    }

    /// <summary>BigInt::bitwiseNOT(x)</summary>
    public static BigInteger BitwiseNot(BigInteger x)
    {
        CountWork(x, 2);
        JsEngine.EnsureCurrentCanAllocate((long)x.GetBitLength() / 8);
        var negated = -x;
        EnsureCanAllocateResult(negated);
        return negated - BigInteger.One;
    }

    /// <summary>BigInt::exponentiate(base, exponent)</summary>
    public static BigInteger Exponentiate(BigInteger @base, BigInteger exponent)
    {
        if (exponent.Sign < 0)
            return ThrowHelper.ThrowRangeError<BigInteger>("Exponent must be non-negative");

        if (exponent.IsZero)
            return BigInteger.One;

        if (@base.IsZero || @base.IsOne)
            return @base;

        if (@base == BigInteger.MinusOne)
            return exponent.IsEven ? BigInteger.One : BigInteger.MinusOne;

        // |base| >= 2: the result has floor(log2(|base|) \u00D7 exponent) + 1 bits. The size is checked before the result is
        // computed: the cost of the exponentiation grows faster than the size of the result. The margin of two bits covers
        // the rounding of the logarithm and the negative results, whose bit length can be one less than the one of their
        // magnitude; the size of a result within the margin is checked once it is computed.
        var maxBitLength = MaxBitLength;
        if (exponent >= maxBitLength)
            return ThrowSizeExceeded();

        var magnitude = BigInteger.Abs(@base);
        if (BigInteger.Log(magnitude, 2) * (double)exponent > maxBitLength + 2)
            return ThrowSizeExceeded();

        return CheckSize(BigIntAlgorithms.Pow(@base, (int)exponent));
    }

    /// <summary>BigInt::multiply(x, y)</summary>
    public static BigInteger Multiply(BigInteger x, BigInteger y)
    {
        // The product has at least bitLength(x) + bitLength(y) - 1 bits (one less for a negative power of two)
        var bitLength = (long)x.GetBitLength() + (long)y.GetBitLength();
        if (bitLength > JsEngineOptions.MinMaxBigIntBitLength && bitLength > MaxBitLength + 2)
            return ThrowSizeExceeded();

        return CheckSize(BigIntAlgorithms.Multiply(x, y));
    }

    /// <summary>BigInt::divide(x, y): truncated toward zero.</summary>
    public static BigInteger Divide(BigInteger x, BigInteger y)
    {
        if (y.IsZero)
            return ThrowHelper.ThrowRangeError<BigInteger>("Division by zero");

        if (BigIntAlgorithms.ShouldSplitDivision(x, y))
            return BigIntAlgorithms.DivRem(x, y, out _);

        CountDivisionWork(x, y);
        return BigInteger.Divide(x, y);
    }

    /// <summary>BigInt::remainder(n, d): the sign of the dividend.</summary>
    public static BigInteger Remainder(BigInteger n, BigInteger d)
    {
        if (d.IsZero)
            return ThrowHelper.ThrowRangeError<BigInteger>("Division by zero");

        if (BigIntAlgorithms.ShouldSplitDivision(n, d))
        {
            _ = BigIntAlgorithms.DivRem(n, d, out var remainder);
            return remainder;
        }

        CountDivisionWork(n, d);
        return BigInteger.Remainder(n, d);
    }

    /// <summary>Counts the work of a division, before it: the division of the runtime cannot be interrupted, and a division that is not split takes at most about 100 ms, unless no limit applies.</summary>
    private static void CountDivisionWork(in BigInteger x, in BigInteger y)
    {
        var dividendBits = (long)x.GetBitLength();
        if (dividendBits <= JsEngineOptions.MinMaxBigIntBitLength)
            return;

        JsEngine.EnsureCurrentCanAllocate(dividendBits / 8);

        // The schoolbook division multiplies the quotient by the divisor. The runtime divides the large values recursively:
        // the smallest of the two is divided by its size to the power 0.4
        var divisorLimbs = ((long)y.GetBitLength() + 31) / 32;
        var quotientLimbs = Math.Max(1, (dividendBits / 32) - divisorLimbs + 1);
        var smallest = (double)Math.Min(divisorLimbs, quotientLimbs);
        var work = Math.Max(divisorLimbs, quotientLimbs) * (smallest <= 64 ? smallest : 64 * Math.Pow(smallest / 64, 0.6));
        JsEngine.CountCurrentLongWork((long)(work / 32) + (dividendBits / 64));
    }

    /// <summary>Checks the memory limit before an operation whose result is about as large as its largest operand: the runtime computes it in a buffer of the same size, which it creates when the pool has none.</summary>
    private static void EnsureCanAllocateResult(in BigInteger x, in BigInteger y = default) => JsEngine.EnsureCurrentCanAllocate(Math.Max((long)x.GetBitLength(), (long)y.GetBitLength()) / 4);

    /// <summary>BigInt::add(x, y)</summary>
    public static BigInteger Add(BigInteger x, BigInteger y)
    {
        CountWork(x);
        CountWork(y);
        EnsureCanAllocateResult(x, y);
        return CheckSize(x + y);
    }

    /// <summary>BigInt::subtract(x, y)</summary>
    public static BigInteger Subtract(BigInteger x, BigInteger y)
    {
        CountWork(x);
        CountWork(y);
        EnsureCanAllocateResult(x, y);
        return CheckSize(x - y);
    }

    /// <summary>BigInt::leftShift(x, y): a negative y shifts to the right (rounding toward -Infinity).</summary>
    public static BigInteger LeftShift(BigInteger x, BigInteger y)
    {
        if (x.IsZero || y.IsZero)
            return x;

        if (y.Sign < 0)
        {
            // Right shift: the result is 0 or -1 when all the bits are shifted out
            if (-y >= (long)x.GetBitLength() + 1)
                return x.Sign < 0 ? BigInteger.MinusOne : BigInteger.Zero;

            CountWork(x);
            EnsureCanAllocateResult(x);
            return x >> (int)-y;
        }

        // The result has bitLength(x) + y bits
        var maxBitLength = MaxBitLength;
        if (y > maxBitLength || (long)x.GetBitLength() + (long)y > maxBitLength)
            return ThrowSizeExceeded();

        CountWork((long)x.GetBitLength() + (long)y);
        JsEngine.EnsureCurrentCanAllocate(((long)x.GetBitLength() + (long)y) / 4);
        return x << (int)y;
    }

    /// <summary>BigInt::signedRightShift(x, y)</summary>
    public static BigInteger SignedRightShift(BigInteger x, BigInteger y) => LeftShift(x, -y);

    /// <summary>BigInt::unsignedRightShift(x, y): always a TypeError.</summary>
    public static BigInteger UnsignedRightShift() => ThrowHelper.ThrowTypeError<BigInteger>("BigInts have no unsigned right shift, use >> instead");

    /// <summary>BigInt::bitwiseAND(x, y)</summary>
    public static BigInteger BitwiseAnd(BigInteger x, BigInteger y)
    {
        CountWork(x);
        CountWork(y);
        EnsureCanAllocateResult(x, y);
        return x & y;
    }

    /// <summary>BigInt::bitwiseOR(x, y)</summary>
    public static BigInteger BitwiseOr(BigInteger x, BigInteger y)
    {
        CountWork(x);
        CountWork(y);
        EnsureCanAllocateResult(x, y);
        return x | y;
    }

    /// <summary>BigInt::bitwiseXOR(x, y)</summary>
    public static BigInteger BitwiseXor(BigInteger x, BigInteger y)
    {
        CountWork(x);
        CountWork(y);
        EnsureCanAllocateResult(x, y);
        return x ^ y;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Comparisons
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Compares two BigInt values: negative, zero or positive.</summary>
    public static int Compare(BigInteger x, BigInteger y)
    {
        CountComparisonWork(x);
        return x.CompareTo(y);
    }

    /// <summary>BigInt::equal(x, y)</summary>
    public static bool Equal(BigInteger x, BigInteger y)
    {
        CountComparisonWork(x);
        return x == y;
    }

    private static void CountComparisonWork(in BigInteger x)
    {
        var bitLength = (long)x.GetBitLength();
        if (bitLength > JsEngineOptions.MinMaxBigIntBitLength)
        {
            JsEngine.CountCurrentVectorizedWork(bitLength / 8);
        }
    }

    /// <summary>Compares a BigInt with a number: negative, zero or positive; null when the number is NaN.</summary>
    public static int? Compare(BigInteger x, double y)
    {
        if (double.IsNaN(y))
            return null;

        if (double.IsPositiveInfinity(y))
            return -1;

        if (double.IsNegativeInfinity(y))
            return 1;

        var floor = Math.Floor(y);
        var comparison = x.CompareTo(new BigInteger(floor));
        if (comparison != 0)
            return comparison;

        // x == floor(y) <= y
        return floor == y ? 0 : -1;
    }

    /// <summary>
    /// IsLessThan(x, y, LeftFirst) (https://tc39.es/ecma262/#sec-islessthan): true, false, or null for undefined (a NaN
    /// operand, or a string that is not a valid BigInt compared with a BigInt).
    /// </summary>
    public static bool? IsLessThan(JsValue x, JsValue y, bool leftFirst)
    {
        JsValue px;
        JsValue py;
        if (leftFirst)
        {
            px = JsOperations.ToPrimitive(x, JsOperations.PreferredType.Number);
            py = JsOperations.ToPrimitive(y, JsOperations.PreferredType.Number);
        }
        else
        {
            py = JsOperations.ToPrimitive(y, JsOperations.PreferredType.Number);
            px = JsOperations.ToPrimitive(x, JsOperations.PreferredType.Number);
        }

        if (px.Cell is JsString sx)
        {
            if (py.Cell is JsString sy)
                return StringOperations.Compare(sx.ToString(), sy.ToString()) < 0;

            if (py.Cell is JsBigInt by)
            {
                var nx = JsOperations.StringToBigInt(sx.ToString());
                return nx is null ? null : Compare(nx.Value, by.Value) < 0;
            }
        }

        if (px.Cell is JsBigInt bx && py.Cell is JsString sy2)
        {
            var ny = JsOperations.StringToBigInt(sy2.ToString());
            return ny is null ? null : Compare(bx.Value, ny.Value) < 0;
        }

        var numericX = JsOperations.ToNumeric(px);
        var numericY = JsOperations.ToNumeric(py);
        if (numericX.IsNumber && numericY.IsNumber)
        {
            var a = numericX.NumberValue;
            var b = numericY.NumberValue;
            if (double.IsNaN(a) || double.IsNaN(b))
                return null;

            return a < b;
        }

        if (numericX.IsBigInt && numericY.IsBigInt)
            return Compare(numericX.AsBigInt(), numericY.AsBigInt()) < 0;

        if (numericX.IsBigInt)
        {
            var comparison = Compare(numericX.AsBigInt(), numericY.NumberValue);
            return comparison is null ? null : comparison < 0;
        }

        var reverse = Compare(numericY.AsBigInt(), numericX.NumberValue);
        return reverse is null ? null : reverse > 0;
    }
}
