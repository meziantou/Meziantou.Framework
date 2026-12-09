namespace Meziantou.Framework.Barcodes.Internal.Pdf417;

/// <summary>Reed-Solomon error correction over the prime field GF(929) (ISO/IEC 15438, 5.10).</summary>
internal static class Pdf417ErrorCorrection
{
    public const int Modulus = 929;

    private const int Order = Modulus - 1;

    private static readonly int[]?[] GeneratorCache = new int[]?[9];

    // 3 generates the multiplicative group of GF(929): Exponents[i] is 3^i (up to 3^928 = 1, the inverse of 1) and
    // Logarithms[3^i] is i
    private static readonly int[] Exponents = CreateExponents();
    private static readonly int[] Logarithms = CreateLogarithms(Exponents);

    /// <summary>Gets the number of error correction codewords of a level: 2^(level + 1).</summary>
    public static int GetCodewordCount(int level) => 2 << level;

    /// <summary>Computes the error correction codewords of the data codewords.</summary>
    /// <param name="data">The data codewords: the symbol length descriptor, the data and the pad codewords.</param>
    /// <param name="level">The error correction level, from 0 to 8.</param>
    /// <param name="destination">Receives the error correction codewords, in the order of the symbol.</param>
    public static void Encode(ReadOnlySpan<int> data, int level, Span<int> destination)
    {
        var coefficients = GetGenerator(level);
        var count = coefficients.Length;
        destination = destination[..count];
        destination.Clear();

        // The remainder of data(x) * x^k by the generator, the coefficient of x^(k - 1) first. The coefficients and the
        // factor are less than the modulus, so their product is less than its square: adding the square keeps each
        // coefficient positive. They are not reduced: a coefficient enters at x^(k - 1) and leaves at x^0 after k steps
        // at most, so it stays below k * 929^2 <= 512 * 929^2 < 2^31. Only the one at x^0, which gives the factor, is
        // reduced.
        foreach (var codeword in data)
        {
            var factor = (codeword + destination[0]) % Modulus;
            for (var i = 0; i < count - 1; i++)
            {
                destination[i] = destination[i + 1] + (Modulus * Modulus) - (factor * coefficients[i]);
            }

            destination[count - 1] = (Modulus * Modulus) - (factor * coefficients[count - 1]);
        }

        // The error correction codewords are the complements of the coefficients of the remainder
        for (var i = 0; i < count; i++)
        {
            destination[i] = Subtract(0, destination[i] % Modulus);
        }
    }

    // The coefficients of g(x) = (x - 3)(x - 3^2)...(x - 3^k), without the leading 1, the coefficient of x^(k - 1) first
    private static int[] GetGenerator(int level)
    {
        var generator = GeneratorCache[level];
        if (generator is not null)
            return generator;

        var count = GetCodewordCount(level);

        // polynomial[i] is the coefficient of x^i
        var polynomial = new int[count + 1];
        polynomial[0] = 1;
        var root = 1;
        for (var degree = 1; degree <= count; degree++)
        {
            root = Multiply(root, 3);
            for (var i = degree; i > 0; i--)
            {
                polynomial[i] = Subtract(polynomial[i - 1], Multiply(root, polynomial[i]));
            }

            polynomial[0] = Subtract(0, Multiply(root, polynomial[0]));
        }

        generator = new int[count];
        for (var i = 0; i < count; i++)
        {
            generator[i] = polynomial[count - 1 - i];
        }

        GeneratorCache[level] = generator;
        return generator;
    }

    /// <summary>
    /// Corrects the codewords in place: the data codewords followed by the error correction codewords, as they are in the
    /// symbol. The code over GF(929) has the roots 3^1 to 3^k: Berlekamp-Massey finds the error locator, Chien search the
    /// positions and Forney the values.
    /// </summary>
    /// <returns>The number of corrected codewords, or -1 when there are too many errors to correct.</returns>
    public static int Correct(Span<int> codewords, int errorCorrectionCount)
    {
        var n = codewords.Length;
        var syndromes = new int[errorCorrectionCount];
        if (!ComputeSyndromes(codewords, syndromes))
            return 0;

        // Berlekamp-Massey, the coefficients lowest degree first
        var current = new int[errorCorrectionCount + 1];
        var previous = new int[errorCorrectionCount + 1];
        current[0] = 1;
        previous[0] = 1;
        var length = 0;
        var shift = 1;
        var previousDiscrepancy = 1;
        for (var k = 0; k < errorCorrectionCount; k++)
        {
            var discrepancy = syndromes[k];
            for (var i = 1; i <= length; i++)
            {
                discrepancy = Add(discrepancy, Multiply(current[i], syndromes[k - i]));
            }

            if (discrepancy is 0)
            {
                shift++;
                continue;
            }

            var factor = Multiply(discrepancy, Inverse(previousDiscrepancy));
            var copy = (int[])current.Clone();
            for (var i = 0; i + shift < current.Length; i++)
            {
                current[i + shift] = Subtract(current[i + shift], Multiply(factor, previous[i]));
            }

            if (2 * length <= k)
            {
                length = k + 1 - length;
                previous = copy;
                previousDiscrepancy = discrepancy;
                shift = 1;
            }
            else
            {
                shift++;
            }
        }

        if (length * 2 > errorCorrectionCount)
            return -1;

        var locator = current.AsSpan(0, length + 1);

        // Ω(x) = S(x)Λ(x) mod x^k
        var evaluator = new int[errorCorrectionCount];
        for (var i = 0; i < errorCorrectionCount; i++)
        {
            var value = 0;
            for (var j = 0; j <= i && j < locator.Length; j++)
            {
                value = Add(value, Multiply(locator[j], syndromes[i - j]));
            }

            evaluator[i] = value;
        }

        // Chien search: the inverse of 3^(n - 1 - index), 3 times larger at each index
        var found = 0;
        var inverse = Inverse(Power(3, n - 1));
        for (var index = 0; index < n; index++, inverse = Multiply(inverse, 3))
        {
            if (Evaluate(locator, inverse) is not 0)
                continue;

            found++;

            // Forney with the first root 3^1: e = -Ω(X^-1) / Λ'(X^-1)
            var derivative = 0;
            for (var i = 1; i < locator.Length; i++)
            {
                derivative = Add(derivative, Multiply(Multiply(i % Modulus, locator[i]), Power(inverse, i - 1)));
            }

            if (derivative is 0)
                return -1;

            var error = Subtract(0, Multiply(Evaluate(evaluator, inverse), Inverse(derivative)));
            codewords[index] = Subtract(codewords[index], error);
        }

        if (found != length)
            return -1;

        // A word with more errors than the code corrects can look correctable: check that the result is a codeword
        return ComputeSyndromes(codewords, syndromes) ? -1 : length;
    }

    // S_j = r(3^(j + 1)), and whether one of them is not zero
    private static bool ComputeSyndromes(ReadOnlySpan<int> codewords, Span<int> syndromes)
    {
        // The codewords of a symbol are in the field: a step of Horner's rule is then one remainder, and four syndromes are
        // evaluated together, their steps do not wait for each other
        var isInField = true;
        foreach (var codeword in codewords)
        {
            isInField &= (uint)codeword < Modulus;
        }

        var hasError = false;
        var j = 0;
        if (isInField)
        {
            for (; j + 4 <= syndromes.Length; j += 4)
            {
                var (root0, root1, root2, root3) = (Power(3, j + 1), Power(3, j + 2), Power(3, j + 3), Power(3, j + 4));
                int value0 = 0, value1 = 0, value2 = 0, value3 = 0;
                foreach (var codeword in codewords)
                {
                    value0 = ((value0 * root0) + codeword) % Modulus;
                    value1 = ((value1 * root1) + codeword) % Modulus;
                    value2 = ((value2 * root2) + codeword) % Modulus;
                    value3 = ((value3 * root3) + codeword) % Modulus;
                }

                (syndromes[j], syndromes[j + 1], syndromes[j + 2], syndromes[j + 3]) = (value0, value1, value2, value3);
                hasError |= (value0 | value1 | value2 | value3) is not 0;
            }
        }

        for (; j < syndromes.Length; j++)
        {
            var root = Power(3, j + 1);
            var value = 0;
            foreach (var codeword in codewords)
            {
                value = Add(Multiply(value, root), codeword % Modulus);
            }

            syndromes[j] = value;
            hasError |= value is not 0;
        }

        return hasError;
    }

    // Evaluates a polynomial, lowest degree first
    private static int Evaluate(ReadOnlySpan<int> polynomial, int x)
    {
        var value = 0;
        for (var i = polynomial.Length - 1; i >= 0; i--)
        {
            value = Add(Multiply(value, x), polynomial[i]);
        }

        return value;
    }

    private static int Power(int value, int exponent)
    {
        value %= Modulus;
        if (value is 0)
            return exponent is 0 ? 1 : 0;

        return Exponents[(int)((long)Logarithms[value] * exponent % Order)];
    }

    // The inverse of a in GF(p), and 0 for 0 like a^(p - 2)
    private static int Inverse(int value)
    {
        value %= Modulus;
        return value is 0 ? 0 : Exponents[Order - Logarithms[value]];
    }

    private static int[] CreateExponents()
    {
        var exponents = new int[Order + 1];
        var value = 1;
        for (var i = 0; i < exponents.Length; i++)
        {
            exponents[i] = value;
            value = value * 3 % Modulus;
        }

        return exponents;
    }

    private static int[] CreateLogarithms(int[] exponents)
    {
        var logarithms = new int[Modulus];
        for (var i = 0; i < Order; i++)
        {
            logarithms[exponents[i]] = i;
        }

        return logarithms;
    }

    private static int Add(int a, int b) => (a + b) % Modulus;

    private static int Subtract(int a, int b) => (a - b + Modulus) % Modulus;

    private static int Multiply(int a, int b) => a * b % Modulus;
}
