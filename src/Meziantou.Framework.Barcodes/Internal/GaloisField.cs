using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// GF(2^8) arithmetic for Reed-Solomon error correction.
/// Uses primitive polynomial x^8 + x^4 + x^3 + x^2 + 1 (0x11D).
/// </summary>
internal static class GaloisField
{
    // Precomputed exponent and logarithm tables for GF(2^8)
    private static ReadOnlySpan<byte> Exp =>
    [
        1, 2, 4, 8, 16, 32, 64, 128, 29, 58, 116, 232, 205, 135, 19, 38,
        76, 152, 45, 90, 180, 117, 234, 201, 143, 3, 6, 12, 24, 48, 96, 192,
        157, 39, 78, 156, 37, 74, 148, 53, 106, 212, 181, 119, 238, 193, 159, 35,
        70, 140, 5, 10, 20, 40, 80, 160, 93, 186, 105, 210, 185, 111, 222, 161,
        95, 190, 97, 194, 153, 47, 94, 188, 101, 202, 137, 15, 30, 60, 120, 240,
        253, 231, 211, 187, 107, 214, 177, 127, 254, 225, 223, 163, 91, 182, 113, 226,
        217, 175, 67, 134, 17, 34, 68, 136, 13, 26, 52, 104, 208, 189, 103, 206,
        129, 31, 62, 124, 248, 237, 199, 147, 59, 118, 236, 197, 151, 51, 102, 204,
        133, 23, 46, 92, 184, 109, 218, 169, 79, 158, 33, 66, 132, 21, 42, 84,
        168, 77, 154, 41, 82, 164, 85, 170, 73, 146, 57, 114, 228, 213, 183, 115,
        230, 209, 191, 99, 198, 145, 63, 126, 252, 229, 215, 179, 123, 246, 241, 255,
        227, 219, 171, 75, 150, 49, 98, 196, 149, 55, 110, 220, 165, 87, 174, 65,
        130, 25, 50, 100, 200, 141, 7, 14, 28, 56, 112, 224, 221, 167, 83, 166,
        81, 162, 89, 178, 121, 242, 249, 239, 195, 155, 43, 86, 172, 69, 138, 9,
        18, 36, 72, 144, 61, 122, 244, 245, 247, 243, 251, 235, 203, 139, 11, 22,
        44, 88, 176, 125, 250, 233, 207, 131, 27, 54, 108, 216, 173, 71, 142, 1,
    ];

    private static ReadOnlySpan<byte> Log =>
    [
        0, 0, 1, 25, 2, 50, 26, 198, 3, 223, 51, 238, 27, 104, 199, 75,
        4, 100, 224, 14, 52, 141, 239, 129, 28, 193, 105, 248, 200, 8, 76, 113,
        5, 138, 101, 47, 225, 36, 15, 33, 53, 147, 142, 218, 240, 18, 130, 69,
        29, 181, 194, 125, 106, 39, 249, 185, 201, 154, 9, 120, 77, 228, 114, 166,
        6, 191, 139, 98, 102, 221, 48, 253, 226, 152, 37, 179, 16, 145, 34, 136,
        54, 208, 148, 206, 143, 150, 219, 189, 241, 210, 19, 92, 131, 56, 70, 64,
        30, 66, 182, 163, 195, 72, 126, 110, 107, 58, 40, 84, 250, 133, 186, 61,
        202, 94, 155, 159, 10, 21, 121, 43, 78, 212, 229, 172, 115, 243, 167, 87,
        7, 112, 192, 247, 140, 128, 99, 13, 103, 74, 222, 237, 49, 197, 254, 24,
        227, 165, 153, 119, 38, 184, 180, 124, 17, 68, 146, 217, 35, 32, 137, 46,
        55, 63, 209, 91, 149, 188, 207, 205, 144, 135, 151, 178, 220, 252, 190, 97,
        242, 86, 211, 171, 20, 42, 93, 158, 132, 60, 57, 83, 71, 109, 65, 162,
        31, 45, 67, 216, 183, 123, 164, 118, 196, 23, 73, 236, 127, 12, 111, 246,
        108, 161, 59, 82, 41, 157, 85, 170, 251, 96, 134, 177, 187, 204, 62, 90,
        203, 89, 95, 176, 156, 169, 160, 81, 11, 245, 22, 235, 122, 117, 44, 215,
        79, 174, 213, 233, 230, 231, 173, 232, 116, 214, 244, 234, 168, 80, 88, 175,
    ];

    // The products of the coefficients of the generator polynomial of each degree (after the leading 1) by every
    // factor, created on first use: GeneratorProducts[degree][(factor * stride) + j] is generator[j + 1] * factor. A
    // stride is a whole number of vectors, and the padding is 0. A second part follows when the stride is up to 32
    // (see GetGeneratorProducts).
    private static readonly byte[]?[] GeneratorProducts = new byte[]?[256];

    public static byte Multiply(byte a, byte b)
    {
        if (a == 0 || b == 0)
        {
            return 0;
        }

        return Exp[(Log[a] + Log[b]) % 255];
    }

    /// <summary>Divides an element by one that is not 0.</summary>
    public static byte Divide(byte a, byte b) => a is 0 ? (byte)0 : Exp[(Log[a] + 255 - Log[b]) % 255];

    /// <summary>Gets α^<paramref name="power"/>, for a power from 0 to 254.</summary>
    public static byte GetPower(int power) => Exp[power];

    public static byte[] GenerateGeneratorPolynomial(int degree)
    {
        var polynomial = new byte[] { 1 };
        for (var i = 0; i < degree; i++)
        {
            var newPoly = new byte[polynomial.Length + 1];
            var factor = Exp[i];
            for (var j = 0; j < polynomial.Length; j++)
            {
                newPoly[j] ^= polynomial[j];
                newPoly[j + 1] ^= Multiply(polynomial[j], factor);
            }

            polynomial = newPoly;
        }

        return polynomial;
    }

    /// <summary>
    /// Computes the error correction codewords of the data: the remainder of its division by the generator polynomial
    /// of the degree (ISO/IEC 18004, 7.5.2).
    /// </summary>
    public static byte[] ComputeRemainder(ReadOnlySpan<byte> data, int degree)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(degree);
        var result = new byte[degree];
        ComputeRemainder(data, result);
        return result;
    }

    /// <summary>Computes the error correction codewords of the data, as many as <paramref name="result"/> holds.</summary>
    public static void ComputeRemainder(ReadOnlySpan<byte> data, Span<byte> result)
    {
        var degree = result.Length;
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(degree, GeneratorProducts.Length, nameof(result));
        if (degree is 0)
            return;

        var products = GetGeneratorProducts(degree);
        switch (GetStride(degree))
        {
            case 16:
                ComputeRemainder16(data, products, result);
                break;

            case 32:
                ComputeRemainder32(data, products, result);
                break;

            default:
                ComputeRemainderInWindow(data, products, result);
                break;
        }
    }

    // The remainder of up to 16 bytes (every Micro QR code, and the blocks of most QR codes) stays in a vector: each step
    // shifts it by 2 bytes, and XORs 2 rows of products. Keeping it in a register avoids reloading the bytes each step
    // stores, which is the chain of dependencies of the division.
    private static void ComputeRemainder16(ReadOnlySpan<byte> data, byte[] products, Span<byte> result)
    {
        var remainder = Vector128<byte>.Zero;
        if ((data.Length & 1) is not 0)
        {
            remainder = Vector128.Create(products.AsSpan(data[0] * 16, 16));
            data = data[1..];
        }

        for (; data.Length >= 2; data = data[2..])
        {
            Divide16(ref remainder, data, 0, products);
        }

        CopyRemainder16(remainder, result);
    }

    // The remainder of 17 to 32 bytes (the largest blocks of QR codes have 30) stays in two vectors
    private static void ComputeRemainder32(ReadOnlySpan<byte> data, byte[] products, Span<byte> result)
    {
        var low = Vector128<byte>.Zero;
        var high = Vector128<byte>.Zero;
        if ((data.Length & 1) is not 0)
        {
            low = Vector128.Create(products.AsSpan(data[0] * 32, 16));
            high = Vector128.Create(products.AsSpan((data[0] * 32) + 16, 16));
            data = data[1..];
        }

        for (; data.Length >= 2; data = data[2..])
        {
            Divide32(ref low, ref high, data, 0, products);
        }

        CopyRemainder32(low, high, result);
    }

    /// <summary>
    /// Computes the error correction codewords of consecutive blocks of data, as <see cref="ComputeRemainder(ReadOnlySpan{byte}, Span{byte})"/>:
    /// some blocks of the same length, then some blocks that have one more codeword.
    /// </summary>
    /// <param name="data">The blocks.</param>
    /// <param name="shortBlockCount">The number of blocks of the smallest length.</param>
    /// <param name="shortBlockLength">The smallest length.</param>
    /// <param name="longBlockCount">The number of blocks that have one more codeword.</param>
    /// <param name="results">Receives the error correction codewords, block after block.</param>
    /// <param name="degree">The number of error correction codewords of a block, up to 32.</param>
    /// <remarks>
    /// Each step of a division needs the result of the previous one, so the processor mostly waits. The divisions of 4 blocks
    /// at the same time take about the time of one.
    /// </remarks>
    public static void ComputeRemainders(ReadOnlySpan<byte> data, int shortBlockCount, int shortBlockLength, int longBlockCount, Span<byte> results, int degree)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(degree);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(degree, 32);
        var products = GetGeneratorProducts(degree);
        var isShort = GetStride(degree) is 16;
        var blockCount = shortBlockCount + longBlockCount;
        if (blockCount is 1)
        {
            ComputeRemainder(data, results[..degree]);
            return;
        }

        Span<byte> remainders = stackalloc byte[4 * 32];
        for (var block = 0; block < blockCount; block += 4)
        {
            // The last blocks are repeated when there are fewer than 4 of them
            var (start0, first0) = GetBlock(data, block);
            var (start1, first1) = GetBlock(data, block + 1);
            var (start2, first2) = GetBlock(data, block + 2);
            var (start3, first3) = GetBlock(data, block + 3);
            if (isShort)
            {
                ComputeRemainders16(data, shortBlockLength, start0, start1, start2, start3, first0, first1, first2, first3, products, remainders);
            }
            else
            {
                ComputeRemainders32(data, shortBlockLength, start0, start1, start2, start3, first0, first1, first2, first3, products, remainders);
            }

            for (var i = 0; i < Math.Min(4, blockCount - block); i++)
            {
                remainders.Slice(i * 32, degree).CopyTo(results[((block + i) * degree)..]);
            }
        }

        // The first codeword of a long block is apart: the others are as many as in a short block, which is the same as
        // a long one that starts with 0
        (int Start, byte First) GetBlock(ReadOnlySpan<byte> data, int index)
        {
            index = Math.Min(index, blockCount - 1);
            var start = index * shortBlockLength;
            if (index < shortBlockCount)
                return (start, 0);

            start += index - shortBlockCount;
            return (start + 1, data[start]);
        }
    }

    private static void ComputeRemainders16(ReadOnlySpan<byte> data, int length, int start0, int start1, int start2, int start3, byte first0, byte first1, byte first2, byte first3, byte[] products, Span<byte> results)
    {
        var remainder0 = Vector128.Create(products.AsSpan(first0 * 16, 16));
        var remainder1 = Vector128.Create(products.AsSpan(first1 * 16, 16));
        var remainder2 = Vector128.Create(products.AsSpan(first2 * 16, 16));
        var remainder3 = Vector128.Create(products.AsSpan(first3 * 16, 16));
        var i = 0;
        if ((length & 1) is not 0)
        {
            DivideByte16(ref remainder0, data[start0], products);
            DivideByte16(ref remainder1, data[start1], products);
            DivideByte16(ref remainder2, data[start2], products);
            DivideByte16(ref remainder3, data[start3], products);
            i = 1;
        }

        for (; i < length; i += 2)
        {
            Divide16(ref remainder0, data, start0 + i, products);
            Divide16(ref remainder1, data, start1 + i, products);
            Divide16(ref remainder2, data, start2 + i, products);
            Divide16(ref remainder3, data, start3 + i, products);
        }

        remainder0.CopyTo(results);
        remainder1.CopyTo(results[32..]);
        remainder2.CopyTo(results[64..]);
        remainder3.CopyTo(results[96..]);
    }

    private static void ComputeRemainders32(ReadOnlySpan<byte> data, int length, int start0, int start1, int start2, int start3, byte first0, byte first1, byte first2, byte first3, byte[] products, Span<byte> results)
    {
        var low0 = Vector128.Create(products.AsSpan(first0 * 32, 16));
        var low1 = Vector128.Create(products.AsSpan(first1 * 32, 16));
        var low2 = Vector128.Create(products.AsSpan(first2 * 32, 16));
        var low3 = Vector128.Create(products.AsSpan(first3 * 32, 16));
        var high0 = Vector128.Create(products.AsSpan((first0 * 32) + 16, 16));
        var high1 = Vector128.Create(products.AsSpan((first1 * 32) + 16, 16));
        var high2 = Vector128.Create(products.AsSpan((first2 * 32) + 16, 16));
        var high3 = Vector128.Create(products.AsSpan((first3 * 32) + 16, 16));
        var i = 0;
        if ((length & 1) is not 0)
        {
            DivideByte32(ref low0, ref high0, data[start0], products);
            DivideByte32(ref low1, ref high1, data[start1], products);
            DivideByte32(ref low2, ref high2, data[start2], products);
            DivideByte32(ref low3, ref high3, data[start3], products);
            i = 1;
        }

        for (; i < length; i += 2)
        {
            Divide32(ref low0, ref high0, data, start0 + i, products);
            Divide32(ref low1, ref high1, data, start1 + i, products);
            Divide32(ref low2, ref high2, data, start2 + i, products);
            Divide32(ref low3, ref high3, data, start3 + i, products);
        }

        low0.CopyTo(results);
        high0.CopyTo(results[16..]);
        low1.CopyTo(results[32..]);
        high1.CopyTo(results[48..]);
        low2.CopyTo(results[64..]);
        high2.CopyTo(results[80..]);
        low3.CopyTo(results[96..]);
        high3.CopyTo(results[112..]);
    }

    // A step of the division by a codeword: shifts the remainder by a byte, and XORs the row of products
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DivideByte16(ref Vector128<byte> remainder, byte value, byte[] products)
    {
        remainder = Shift(remainder, Vector128<byte>.Zero, 1) ^ Vector128.Create(products.AsSpan((value ^ remainder.GetElement(0)) * 16, 16));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DivideByte32(ref Vector128<byte> low, ref Vector128<byte> high, byte value, byte[] products)
    {
        var row = products.AsSpan((value ^ low.GetElement(0)) * 32, 32);
        low = Shift(low, high, 1) ^ Vector128.Create(row);
        high = Shift(high, Vector128<byte>.Zero, 1) ^ Vector128.Create(row[16..]);
    }

    // Two steps of the division, by the codewords at an index and the next one: the products of the first factor are the ones
    // that the second step shifts and reduces, in the second part of the table
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Divide16(ref Vector128<byte> remainder, ReadOnlySpan<byte> data, int index, byte[] products)
    {
        var factors = BinaryPrimitives.ReadUInt16LittleEndian(data[index..]) ^ remainder.AsUInt16().GetElement(0);
        remainder = Shift(remainder, Vector128<byte>.Zero, 2)
            ^ Vector128.Create(products.AsSpan((256 + (factors & 0xFF)) * 16, 16))
            ^ Vector128.Create(products.AsSpan((factors >> 8) * 16, 16));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Divide32(ref Vector128<byte> low, ref Vector128<byte> high, ReadOnlySpan<byte> data, int index, byte[] products)
    {
        var factors = BinaryPrimitives.ReadUInt16LittleEndian(data[index..]) ^ low.AsUInt16().GetElement(0);
        var first = products.AsSpan((256 + (factors & 0xFF)) * 32, 32);
        var second = products.AsSpan((factors >> 8) * 32, 32);
        low = Shift(low, high, 2) ^ Vector128.Create(first) ^ Vector128.Create(second);
        high = Shift(high, Vector128<byte>.Zero, 2) ^ Vector128.Create(first[16..]) ^ Vector128.Create(second[16..]);
    }

    private static void CopyRemainder16(Vector128<byte> remainder, Span<byte> result)
    {
        Span<byte> bytes = stackalloc byte[16];
        remainder.CopyTo(bytes);
        bytes[..result.Length].CopyTo(result);
    }

    private static void CopyRemainder32(Vector128<byte> low, Vector128<byte> high, Span<byte> result)
    {
        Span<byte> bytes = stackalloc byte[32];
        low.CopyTo(bytes);
        high.CopyTo(bytes[16..]);
        bytes[..result.Length].CopyTo(result);
    }

    // Moves each byte to the previous lane, and sets the last lane to 0 (the shuffle gives 0 for an index out of range)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<byte> ShiftLeft(Vector128<byte> value)
    {
        return Vector128.Shuffle(value, Vector128.Create((byte)1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16));
    }

    // Moves each byte to the previous lane, and sets the last lane to the first byte of the next vector
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<byte> ShiftLeft(Vector128<byte> value, Vector128<byte> next) => Shift(value, next, 1);

    // Moves each byte to the next lane, and sets the first lane to the last byte of the previous vector
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<byte> ShiftRight(Vector128<byte> value, Vector128<byte> previous)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.ExtractVector128(previous, value, 15);

        if (Ssse3.IsSupported)
            return Ssse3.AlignRight(value, previous, 15);

        return Vector128.Shuffle(value, Vector128.Create((byte)0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14)).WithElement(0, previous.GetElement(15));
    }

    // Moves each byte 1 or 2 lanes before, and sets the last lanes to the first bytes of the next vector
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Shift(Vector128<byte> value, Vector128<byte> next, [ConstantExpected(Max = (byte)15)] byte count)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.ExtractVector128(value, next, count);

        if (Ssse3.IsSupported)
            return Ssse3.AlignRight(next, value, count);

        var low = value.AsUInt64();
        var middle = Vector128.Create(low.GetElement(1), next.AsUInt64().GetElement(0));
        return ((low >> (8 * count)) | (middle << (64 - (8 * count)))).AsByte();
    }

    private static void ComputeRemainderInWindow(ReadOnlySpan<byte> data, byte[] products, Span<byte> result)
    {
        var degree = result.Length;
        var stride = GetStride(degree);

        // The remainder after the codeword i is window[i + 1 .. i + 1 + degree]: each step drops its first byte, which is
        // the shift of the division, instead of moving the others. The bytes after the remainder are 0, and the padding of
        // the rows of products is 0, so XORing a whole row changes nothing past the remainder.
        var windowLength = data.Length + stride;
        byte[]? rented = null;
        var window = windowLength <= 512 ? stackalloc byte[512] : (rented = ArrayPool<byte>.Shared.Rent(windowLength));
        window = window[..windowLength];
        window.Clear();
        for (var i = 0; i < data.Length; i++)
        {
            var factor = data[i] ^ window[i];
            Xor(window.Slice(i + 1, stride), products.AsSpan(factor * stride, stride));
        }

        window.Slice(data.Length, degree).CopyTo(result);
        if (rented is not null)
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    // XORs the source into the destination, whose lengths are the same multiple of the size of a vector
    private static void Xor(Span<byte> destination, ReadOnlySpan<byte> source)
    {
        for (var i = 0; i < destination.Length; i += Vector128<byte>.Count)
        {
            var value = Vector128.Create(destination[i..]) ^ Vector128.Create(source[i..]);
            value.CopyTo(destination[i..]);
        }
    }

    private static int GetStride(int degree) => (degree + Vector128<byte>.Count - 1) & ~(Vector128<byte>.Count - 1);

    private static byte[] GetGeneratorProducts(int degree)
    {
        // Two threads may create the products of a degree at the same time: they get equal arrays
        var products = Volatile.Read(ref GeneratorProducts[degree]);
        if (products is null)
        {
            var generator = GenerateGeneratorPolynomial(degree);
            var stride = GetStride(degree);
            products = new byte[(stride <= 32 ? 2 : 1) * 256 * stride];
            for (var factor = 1; factor < 256; factor++)
            {
                for (var j = 0; j < degree; j++)
                {
                    products[(factor * stride) + j] = Multiply(generator[j + 1], (byte)factor);
                }
            }

            // The products of up to 32 coefficients are followed by the ones after another step of the division: it shifts the
            // row of a factor, and XORs the row of the byte that goes out
            for (var factor = 1; stride <= 32 && factor < 256; factor++)
            {
                var row = products.AsSpan(factor * stride, stride);
                var next = products.AsSpan((256 + factor) * stride, stride);
                products.AsSpan(row[0] * stride, stride).CopyTo(next);
                for (var j = 0; j + 1 < stride; j++)
                {
                    next[j] ^= row[j + 1];
                }
            }

            Volatile.Write(ref GeneratorProducts[degree], products);
        }

        return products;
    }
}
