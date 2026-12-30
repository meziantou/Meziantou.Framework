using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Corrects the blocks of the QR codes, whose error correction has at most 30 codewords, in vectors. The results are the ones
/// of <see cref="ReedSolomonDecoder.Correct"/>, which corrects the codewords of every field one coefficient at a time.
/// </summary>
/// <remarks>
/// Every step only multiplies vectors by a constant: the product of a constant by a byte is the XOR of its products by the two
/// nibbles of the byte, which a shuffle looks up in the 16 products of the constant by a nibble.
/// </remarks>
internal static class QRReedSolomonDecoder
{
    /// <summary>The largest number of error correction codewords of a block.</summary>
    public const int MaximumErrorCorrectionCodewords = 30;

    /// <summary>The largest number of codewords of a block.</summary>
    public const int MaximumBlockLength = 255;

    private const int MaximumErrors = MaximumErrorCorrectionCodewords / 2;

    // The number of coefficients of the polynomials: two vectors
    private const int PolynomialLength = 32;

    // The degrees of the codewords, rounded up to a whole number of vectors
    private const int DegreeCount = MaximumBlockLength + 1;

    // The products of each factor by the 16 values of the low nibble, then by the ones of the high nibble
    private static readonly byte[] NibbleProducts = CreateNibbleProducts();

    // SyndromePowers[(degree * PolynomialLength) + j] is α^(degree * j)
    private static readonly byte[] SyndromePowers = CreatePowers(MaximumErrorCorrectionCodewords, PolynomialLength, isInverse: false);

    // LocatorPowers[(i * DegreeCount) + degree] is α^(-degree * i)
    private static readonly byte[] LocatorPowers = CreatePowers(MaximumErrors + 1, DegreeCount, isInverse: true);

    /// <summary>Corrects the data codewords of a block that has errors.</summary>
    /// <param name="data">The data codewords of the block.</param>
    /// <param name="difference">
    /// The XOR of the error correction codewords of the block and of the ones computed from its data. They are not all 0. The
    /// block and this difference have the same syndromes, and the difference has fewer codewords.
    /// </param>
    /// <returns>The number of errors, including the ones of the error correction codewords, or -1 when there are too many errors to correct.</returns>
    public static int Correct(Span<byte> data, ReadOnlySpan<byte> difference)
    {
        var codewordCount = data.Length + difference.Length;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(difference.Length, MaximumErrorCorrectionCodewords, nameof(difference));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(codewordCount, MaximumBlockLength, nameof(data));

        ComputeSyndromes(difference, out var syndromes, out var highSyndromes);
        var errorCount = ComputeErrorLocator(syndromes, highSyndromes, difference.Length, out var locator);
        if (errorCount * 2 > difference.Length)
            return -1;

        // The error evaluator is S(x)Λ(x) mod x^(number of errors): the next coefficients are 0, because the locator is the
        // recurrence of the syndromes
        var evaluator = Vector128<byte>.Zero;
        var shifted = syndromes;
        for (var i = 0; i < errorCount; i++)
        {
            evaluator ^= Multiply(shifted, locator.GetElement(i));
            shifted = GaloisField.ShiftRight(shifted, Vector128<byte>.Zero);
        }

        // Chien search: evaluates the polynomials at the inverse of the position of each codeword, α^-degree. The odd
        // powers of the locator are apart. In a field of characteristic 2, they are x Λ'(x).
        var vectorCount = (codewordCount + Vector128<byte>.Count - 1) / Vector128<byte>.Count;
        Span<Vector128<byte>> even = stackalloc Vector128<byte>[DegreeCount / 16];
        Span<Vector128<byte>> odd = stackalloc Vector128<byte>[DegreeCount / 16];
        Span<Vector128<byte>> evaluations = stackalloc Vector128<byte>[DegreeCount / 16];
        even = even[..vectorCount];
        odd = odd[..vectorCount];
        evaluations = evaluations[..vectorCount];
        even.Clear();
        odd.Clear();
        evaluations.Clear();
        for (var i = 0; i <= errorCount; i++)
        {
            var powers = LocatorPowers.AsSpan(i * DegreeCount, DegreeCount);
            AddProducts((i & 1) is 0 ? even : odd, powers, locator.GetElement(i));
            if (i < errorCount)
            {
                AddProducts(evaluations, powers, evaluator.GetElement(i));
            }
        }

        // Forney: the value of an error at X is X Ω(1/X) / Λ'(1/X), which is Ω(1/X) divided by the odd powers of Λ(1/X)
        Span<byte> degrees = stackalloc byte[MaximumErrors];
        Span<byte> values = stackalloc byte[MaximumErrors];
        var found = 0;
        for (var i = 0; i < vectorCount; i++)
        {
            for (var roots = Vector128.Equals(even[i], odd[i]).ExtractMostSignificantBits(); roots is not 0; roots &= roots - 1)
            {
                var lane = BitOperations.TrailingZeroCount(roots);
                var degree = (i * Vector128<byte>.Count) + lane;
                if (degree >= codewordCount)
                    break;

                // A polynomial does not have more roots than its degree, and its derivative is not 0 at a simple root
                var derivative = odd[i].GetElement(lane);
                if (found == errorCount || derivative is 0)
                    return -1;

                degrees[found] = (byte)degree;
                values[found] = GaloisField.Divide(evaluations[i].GetElement(lane), derivative);
                found++;
            }
        }

        // The errors have the syndromes: a recurrence of the same length as its number of distinct roots only has these solutions
        if (found != errorCount)
            return -1;

        for (var i = 0; i < found; i++)
        {
            var index = codewordCount - 1 - degrees[i];
            if (index < data.Length)
            {
                data[index] ^= values[i];
            }
        }

        return errorCount;
    }

    // The syndromes S_j = r(α^j), from the lowest one, of codewords that are the coefficients of r, highest degree first
    private static void ComputeSyndromes(ReadOnlySpan<byte> codewords, out Vector128<byte> low, out Vector128<byte> high)
    {
        low = Vector128<byte>.Zero;
        high = Vector128<byte>.Zero;
        for (var i = 0; i < codewords.Length; i++)
        {
            var powers = SyndromePowers.AsSpan((codewords.Length - 1 - i) * PolynomialLength, PolynomialLength);
            low ^= Multiply(Vector128.Create(powers), codewords[i]);
            high ^= Multiply(Vector128.Create(powers[16..]), codewords[i]);
        }
    }

    /// <summary>
    /// Computes the error locator Λ(x), lowest degree first, with the Berlekamp-Massey algorithm, and returns the number of
    /// errors. The locator has the coefficients up to the degree 15, which are all of them when the errors can be corrected.
    /// </summary>
    /// <remarks>
    /// The discrepancy of each step is a coefficient of S(x)Λ(x), so the algorithm updates this product as it updates the
    /// locator, instead of adding the products of the coefficients of the two polynomials.
    /// </remarks>
    private static int ComputeErrorLocator(Vector128<byte> lowSyndromes, Vector128<byte> highSyndromes, int syndromeCount, out Vector128<byte> locator)
    {
        // The coefficients of S(x)Λ(x) from the current step, and the ones of the previous locator, from the next step
        var (lowProduct, highProduct) = (lowSyndromes, highSyndromes);
        var (lowPrevious, highPrevious) = (lowSyndromes, highSyndromes);

        // The locator, and the previous one divided by its discrepancy, and shifted by the number of steps since then
        var lowLocator = Vector128.CreateScalar((byte)1);
        var highLocator = Vector128<byte>.Zero;
        var lowCorrection = Vector128.Create((byte)0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var highCorrection = Vector128<byte>.Zero;
        var length = 0;
        for (var step = 0; step < syndromeCount; step++)
        {
            var discrepancy = lowProduct.GetElement(0);
            lowProduct = GaloisField.ShiftLeft(lowProduct, highProduct);
            highProduct = GaloisField.ShiftLeft(highProduct);
            if (discrepancy is not 0)
            {
                var (nextLowLocator, nextHighLocator) = (lowLocator ^ Multiply(lowCorrection, discrepancy), highLocator ^ Multiply(highCorrection, discrepancy));
                var (nextLowProduct, nextHighProduct) = (lowProduct ^ Multiply(lowPrevious, discrepancy), highProduct ^ Multiply(highPrevious, discrepancy));
                if (2 * length <= step)
                {
                    length = step + 1 - length;
                    var inverse = GaloisField.Divide(1, discrepancy);
                    lowCorrection = Multiply(lowLocator, inverse);
                    highCorrection = Multiply(highLocator, inverse);
                    lowPrevious = Multiply(lowProduct, inverse);
                    highPrevious = Multiply(highProduct, inverse);
                }

                (lowLocator, highLocator) = (nextLowLocator, nextHighLocator);
                (lowProduct, highProduct) = (nextLowProduct, nextHighProduct);
            }

            highCorrection = GaloisField.ShiftRight(highCorrection, lowCorrection);
            lowCorrection = GaloisField.ShiftRight(lowCorrection, Vector128<byte>.Zero);
        }

        locator = lowLocator;
        return length;
    }

    // Adds the products of the first bytes by a factor to the vectors
    private static void AddProducts(Span<Vector128<byte>> destination, ReadOnlySpan<byte> bytes, byte factor)
    {
        var products = NibbleProducts.AsSpan(factor * 32, 32);
        var lowProducts = Vector128.Create(products);
        var highProducts = Vector128.Create(products[16..]);
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] ^= Multiply(Vector128.Create(bytes.Slice(i * 16, 16)), lowProducts, highProducts);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Multiply(Vector128<byte> value, byte factor)
    {
        var products = NibbleProducts.AsSpan(factor * 32, 32);
        return Multiply(value, Vector128.Create(products), Vector128.Create(products[16..]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Multiply(Vector128<byte> value, Vector128<byte> lowProducts, Vector128<byte> highProducts)
    {
        // The indices are from 0 to 15: the result does not depend on the processor
        return Vector128.ShuffleNative(lowProducts, value & Vector128.Create((byte)0xF)) ^ Vector128.ShuffleNative(highProducts, value >> 4);
    }

    private static byte[] CreateNibbleProducts()
    {
        var result = new byte[256 * 32];
        for (var factor = 0; factor < 256; factor++)
        {
            for (var nibble = 0; nibble < 16; nibble++)
            {
                result[(factor * 32) + nibble] = GaloisField.Multiply((byte)factor, (byte)nibble);
                result[(factor * 32) + 16 + nibble] = GaloisField.Multiply((byte)factor, (byte)(nibble << 4));
            }
        }

        return result;
    }

    // The powers α^(row * column), or their inverses
    private static byte[] CreatePowers(int rowCount, int columnCount, bool isInverse)
    {
        var result = new byte[rowCount * columnCount];
        for (var row = 0; row < rowCount; row++)
        {
            for (var column = 0; column < columnCount; column++)
            {
                var power = row * column % 255;
                result[(row * columnCount) + column] = GaloisField.GetPower(isInverse ? (255 - power) % 255 : power);
            }
        }

        return result;
    }
}
