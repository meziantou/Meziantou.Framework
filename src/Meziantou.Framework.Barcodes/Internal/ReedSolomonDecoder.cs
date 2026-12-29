namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Corrects the errors of a Reed-Solomon codeword over GF(2^m): syndromes, Berlekamp-Massey for the error locator,
/// Chien search for the error positions and Forney for the error values.
/// </summary>
internal static class ReedSolomonDecoder
{
    /// <summary>
    /// Corrects <paramref name="codewords"/> in place: the data codewords followed by <paramref name="errorCorrectionCount"/>
    /// error correction codewords, highest degree first.
    /// </summary>
    /// <param name="field">The field of the codewords.</param>
    /// <param name="codewords">The codewords to correct.</param>
    /// <param name="errorCorrectionCount">The number of error correction codewords.</param>
    /// <param name="firstRoot">The power of α of the first root of the generator polynomial: 0 for QR codes, 1 for Data Matrix and Aztec.</param>
    /// <returns>The number of corrected codewords, or -1 when there are too many errors to correct.</returns>
    public static int Correct(BinaryGaloisField field, Span<int> codewords, int errorCorrectionCount, int firstRoot)
    {
        if (errorCorrectionCount <= 0)
            return 0;

        Span<int> syndromes = errorCorrectionCount <= 256 ? stackalloc int[errorCorrectionCount] : new int[errorCorrectionCount];
        if (!ComputeSyndromes(field, codewords, firstRoot, syndromes))
            return 0;

        var errors = FindErrors(field, codewords.Length, syndromes, firstRoot);
        if (errors is null)
            return -1;

        foreach (var (index, value) in errors)
        {
            codewords[index] ^= value;
        }

        return errors.Length;
    }

    /// <summary>The largest number of codewords of a block of a QR code.</summary>
    public const int MaximumQRCodeBlockLength = 255;

    /// <summary>Corrects a block of a QR code, a Micro QR code or an rMQR code in place, as <see cref="Correct"/>.</summary>
    /// <remarks>
    /// Most blocks have no error: their error correction codewords are the ones of their data. The syndromes of the other
    /// ones are those of the difference, which has fewer codewords than the block.
    /// </remarks>
    public static int CorrectQRCode(Span<byte> codewords, int errorCorrectionCount)
    {
        Span<byte> expected = stackalloc byte[errorCorrectionCount];
        var errorCorrection = codewords[^errorCorrectionCount..];
        GaloisField.ComputeRemainder(codewords[..^errorCorrectionCount], expected);
        if (errorCorrection.SequenceEqual(expected))
            return 0;

        Span<int> difference = stackalloc int[errorCorrectionCount];
        for (var i = 0; i < difference.Length; i++)
        {
            difference[i] = errorCorrection[i] ^ expected[i];
        }

        var field = BinaryGaloisField.QRCode256;
        Span<int> syndromes = stackalloc int[errorCorrectionCount];
        ComputeSyndromes(field, difference, firstRoot: 0, syndromes);
        var errors = FindErrors(field, codewords.Length, syndromes, firstRoot: 0);
        if (errors is null)
            return -1;

        foreach (var (index, value) in errors)
        {
            codewords[index] ^= (byte)value;
        }

        return errors.Length;
    }

    /// <summary>Finds the errors that have the syndromes: the index of the codewords, and the values to add to them.</summary>
    /// <returns>The errors, or <see langword="null"/> when there are too many of them to correct.</returns>
    private static (int Index, int Value)[]? FindErrors(BinaryGaloisField field, int codewordCount, ReadOnlySpan<int> syndromes, int firstRoot)
    {
        var locator = ComputeErrorLocator(field, syndromes, out var errorCount);
        if (errorCount * 2 > syndromes.Length)
            return null;

        // Chien search: the roots of the locator are the inverses of the error positions α^(degree)
        var order = field.Size - 1;
        var errors = new (int Index, int Value)[errorCount];
        var found = 0;
        for (var index = 0; index < codewordCount; index++)
        {
            var degree = codewordCount - 1 - index;
            if (Evaluate(field, locator, GetInversePower(degree, order)) is 0)
            {
                if (found == errorCount)
                    return null;

                errors[found++].Index = index;
            }
        }

        if (found != errorCount)
            return null;

        // Forney: the error evaluator is Ω(x) = S(x)Λ(x) mod x^(2t), and the error value is X^(1-b) Ω(X^-1) / Λ'(X^-1).
        // The coefficients of Ω from the number of errors are 0: the locator is the recurrence of the syndromes.
        var evaluator = new int[errorCount];
        for (var i = 0; i < evaluator.Length; i++)
        {
            var value = 0;
            for (var j = 0; j <= i; j++)
            {
                value ^= field.Multiply(locator[j], syndromes[i - j]);
            }

            evaluator[i] = value;
        }

        foreach (ref var error in errors.AsSpan())
        {
            // The odd powers of the locator give its derivative, in the powers of X^-2
            var degree = codewordCount - 1 - error.Index;
            var inverse = GetInversePower(degree, order);
            var inverseSquare = 2 * inverse % order;
            var derivative = 0;
            for (var i = errorCount | 1; i > 0; i -= 2)
            {
                derivative = field.MultiplyByPower(derivative, inverseSquare) ^ (i < locator.Length ? locator[i] : 0);
            }

            if (derivative is 0)
                return null;

            var value = field.Multiply(Evaluate(field, evaluator, inverse), field.Inverse(derivative));
            error.Value = field.Multiply(value, field.Exp(degree * (1 - firstRoot)));
        }

        // A codeword with more errors than the code corrects can look correctable: check that the errors have the syndromes
        for (var j = 0; j < syndromes.Length; j++)
        {
            var syndrome = 0;
            foreach (var (index, value) in errors)
            {
                syndrome ^= field.MultiplyByPower(value, (int)((long)(codewordCount - 1 - index) * (j + firstRoot) % order));
            }

            if (syndrome != syndromes[j])
                return null;
        }

        return errors;

        // The power of α of the inverse of α^degree
        static int GetInversePower(int degree, int order) => (order - (degree % order)) % order;
    }

    /// <summary>Computes the syndromes S_j = r(α^(j + b)), and returns whether one of them is not zero.</summary>
    private static bool ComputeSyndromes(BinaryGaloisField field, ReadOnlySpan<int> codewords, int firstRoot, Span<int> syndromes)
    {
        var hasError = false;
        for (var j = 0; j < syndromes.Length; j++)
        {
            var root = (j + firstRoot) % (field.Size - 1);
            var value = 0;
            foreach (var codeword in codewords)
            {
                value = field.MultiplyByPower(value, root) ^ codeword;
            }

            syndromes[j] = value;
            hasError |= value is not 0;
        }

        return hasError;
    }

    /// <summary>Computes the error locator Λ(x), lowest degree first, with the Berlekamp-Massey algorithm.</summary>
    private static int[] ComputeErrorLocator(BinaryGaloisField field, ReadOnlySpan<int> syndromes, out int errorCount)
    {
        var current = new int[syndromes.Length + 1];
        var previous = new int[syndromes.Length + 1];
        var temporary = new int[syndromes.Length + 1];
        current[0] = 1;
        previous[0] = 1;
        var length = 0;
        var previousLength = 0;
        var shift = 1;
        var previousDiscrepancy = 1;

        for (var n = 0; n < syndromes.Length; n++)
        {
            var discrepancy = syndromes[n];
            for (var i = 1; i <= length; i++)
            {
                discrepancy ^= field.Multiply(current[i], syndromes[n - i]);
            }

            if (discrepancy is 0)
            {
                shift++;
                continue;
            }

            var factor = field.Multiply(discrepancy, field.Inverse(previousDiscrepancy));
            if (2 * length <= n)
            {
                current.CopyTo(temporary.AsSpan());
                SubtractShifted(field, current, previous.AsSpan(0, previousLength + 1), factor, shift);
                previousLength = length;
                length = n + 1 - length;
                temporary.CopyTo(previous.AsSpan());
                previousDiscrepancy = discrepancy;
                shift = 1;
            }
            else
            {
                SubtractShifted(field, current, previous.AsSpan(0, previousLength + 1), factor, shift);
                shift++;
            }
        }

        errorCount = length;
        return current[..(length + 1)];
    }

    // target -= factor * x^shift * source, for a factor that is not 0
    private static void SubtractShifted(BinaryGaloisField field, Span<int> target, ReadOnlySpan<int> source, int factor, int shift)
    {
        var power = field.Log(factor);
        target = target[shift..];
        for (var i = 0; i < source.Length && i < target.Length; i++)
        {
            target[i] ^= field.MultiplyByPower(source[i], power);
        }
    }

    // Evaluates a polynomial, lowest degree first, at a power of α, with Horner's rule
    private static int Evaluate(BinaryGaloisField field, ReadOnlySpan<int> polynomial, int power)
    {
        var value = 0;
        for (var i = polynomial.Length - 1; i >= 0; i--)
        {
            value = field.MultiplyByPower(value, power) ^ polynomial[i];
        }

        return value;
    }
}
