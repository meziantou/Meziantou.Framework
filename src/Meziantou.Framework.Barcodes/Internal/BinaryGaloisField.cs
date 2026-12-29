using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// GF(2^m) arithmetic and Reed-Solomon encoding for the symbologies whose generator polynomials have the roots
/// α^1 to α^n: Data Matrix and Aztec. (QR codes use <see cref="GaloisField"/>, whose roots start at α^0.)
/// <see cref="ReedSolomonDecoder"/> decodes the codewords of every field, QR codes included.
/// </summary>
internal sealed class BinaryGaloisField
{
    private readonly int[] _exp;
    private readonly int[] _log;
    private readonly int[]?[] _generators;
    private readonly int[]?[] _generatorLogarithms;

    // _extendedExp[i] is _exp[i % (Size - 1)] below ZeroLogarithm, and 0 after: the sum of two logarithms gives the product,
    // the logarithm of 0 being ZeroLogarithm
    private readonly int[] _extendedExp;

    // For the fields of 256 elements, the products of each element by the 16 values of a nibble:
    // _nibbleProducts[(factor * 32) + n] is factor * n, and _nibbleProducts[(factor * 32) + 16 + n] is factor * (n << 4)
    private readonly byte[]? _nibbleProducts;

    // For the fields of 256 elements, the nibbles of the coefficients of the generator of each degree after the leading 1,
    // padded with 0 to a whole number of vectors: the low nibbles, then the high nibbles
    private readonly byte[]?[] _generatorNibbles;

    private BinaryGaloisField(int size, int primitivePolynomial)
    {
        Size = size;
        _exp = new int[size];
        _log = new int[size];
        var value = 1;
        for (var i = 0; i < size - 1; i++)
        {
            _exp[i] = value;
            _log[value] = i;
            value <<= 1;
            if (value >= size)
            {
                value ^= primitivePolynomial;
            }
        }

        _generators = new int[]?[size];
        _generatorLogarithms = new int[]?[size];
        _generatorNibbles = new byte[]?[size];

        // ZeroLogarithm (2 * (size - 1)) plus any logarithm is past the exponents, where the products are 0
        _log[0] = ZeroLogarithm;
        _extendedExp = new int[(2 * ZeroLogarithm) + 1];
        for (var i = 0; i < ZeroLogarithm; i++)
        {
            _extendedExp[i] = _exp[i % (size - 1)];
        }

        if (size is 256)
        {
            _nibbleProducts = new byte[256 * 32];
            for (var factor = 1; factor < 256; factor++)
            {
                for (var nibble = 1; nibble < 16; nibble++)
                {
                    _nibbleProducts[(factor * 32) + nibble] = (byte)Multiply(factor, nibble);
                    _nibbleProducts[(factor * 32) + 16 + nibble] = (byte)Multiply(factor, nibble << 4);
                }
            }
        }
    }

    /// <summary>GF(256), x^8 + x^4 + x^3 + x^2 + 1: QR codes, Micro QR codes and rMQR codes.</summary>
    public static BinaryGaloisField QRCode256 { get; } = new(256, 0x11D);

    /// <summary>GF(16), x^4 + x + 1: the mode message of Aztec symbols.</summary>
    public static BinaryGaloisField Aztec16 { get; } = new(16, 0x13);

    /// <summary>GF(64), x^6 + x + 1: Aztec symbols of 1 or 2 layers.</summary>
    public static BinaryGaloisField Aztec64 { get; } = new(64, 0x43);

    /// <summary>GF(256), x^8 + x^5 + x^3 + x^2 + 1: Data Matrix, and Aztec symbols of 3 to 8 layers.</summary>
    public static BinaryGaloisField Field256 { get; } = new(256, 0x12D);

    /// <summary>GF(1024), x^10 + x^3 + 1: Aztec symbols of 9 to 22 layers.</summary>
    public static BinaryGaloisField Aztec1024 { get; } = new(1024, 0x409);

    /// <summary>GF(4096), x^12 + x^6 + x^5 + x^3 + 1: Aztec symbols of 23 to 32 layers.</summary>
    public static BinaryGaloisField Aztec4096 { get; } = new(4096, 0x1069);

    public int Size { get; }

    // A logarithm that gives a product of 0 in the extended exponent table, whatever the logarithm it is added to
    private int ZeroLogarithm => 2 * (Size - 1);

    public int Multiply(int a, int b) => _extendedExp[_log[a] + _log[b]];

    /// <summary>Multiplies an element by α^<paramref name="power"/>, for a power from 0 to <see cref="Size"/> - 2.</summary>
    public int MultiplyByPower(int value, int power) => _extendedExp[_log[value] + power];

    /// <summary>Gets α^<paramref name="power"/>, for any power, negative ones included.</summary>
    public int Exp(int power)
    {
        var order = Size - 1;
        power %= order;
        if (power < 0)
        {
            power += order;
        }

        return _exp[power];
    }

    /// <summary>Gets the logarithm of a non-zero element.</summary>
    public int Log(int value) => _log[value];

    /// <summary>Gets the multiplicative inverse of a non-zero element.</summary>
    public int Inverse(int value) => Exp(-Log(value));

    /// <summary>Computes the error correction codewords of <paramref name="data"/>, highest degree first.</summary>
    public void ComputeErrorCorrection(ReadOnlySpan<int> data, Span<int> errorCorrection)
    {
        if (_nibbleProducts is not null && errorCorrection.Length is > 0 and < 256)
        {
            ComputeErrorCorrectionWithVectors(data, errorCorrection, _nibbleProducts);
            return;
        }

        if (Size > 256 && errorCorrection.Length > 0)
        {
            ComputeErrorCorrectionWithRows(data, errorCorrection);
            return;
        }

        // The sum of two logarithms indexes the extended exponent table directly, without the modulo and the checks for
        // 0 of Multiply
        var generatorLogarithms = GetGeneratorLogarithms(errorCorrection.Length);
        var exp = _extendedExp;
        var log = _log;
        errorCorrection.Clear();
        foreach (var codeword in data)
        {
            // Shift the remainder left by 1, and add the generator multiplied by the factor
            var factor = codeword ^ errorCorrection[0];
            if (factor == 0)
            {
                errorCorrection[1..].CopyTo(errorCorrection);
                errorCorrection[^1] = 0;
                continue;
            }

            var factorLogarithm = log[factor];
            for (var j = 0; j < errorCorrection.Length - 1; j++)
            {
                errorCorrection[j] = errorCorrection[j + 1] ^ exp[factorLogarithm + generatorLogarithms[j]];
            }

            errorCorrection[^1] = exp[factorLogarithm + generatorLogarithms[^1]];
        }
    }

    // In a field of 256 elements, the remainder is in vectors of 16 bytes. Each step multiplies the coefficients of the
    // generator by the factor 16 at a time: the product of the factor by a byte is the XOR of its products by the low
    // and the high nibbles of the byte, which a shuffle looks up in the 16 products of the factor by the nibbles.
    private void ComputeErrorCorrectionWithVectors(ReadOnlySpan<int> data, Span<int> errorCorrection, byte[] nibbleProducts)
    {
        var vectorCount = (errorCorrection.Length + Vector128<byte>.Count - 1) / Vector128<byte>.Count;
        var generatorNibbles = GetGeneratorNibbles(errorCorrection.Length);
        Span<Vector128<byte>> remainder = stackalloc Vector128<byte>[vectorCount];
        remainder.Clear();
        foreach (var codeword in data)
        {
            var factor = (byte)codeword ^ remainder[0].GetElement(0);
            var lowProducts = Vector128.Create(nibbleProducts.AsSpan(factor * 32, 16));
            var highProducts = Vector128.Create(nibbleProducts.AsSpan((factor * 32) + 16, 16));
            for (var i = 0; i < remainder.Length; i++)
            {
                var next = i + 1 < remainder.Length ? remainder[i + 1].GetElement(0) : (byte)0;
                var lowNibbles = Vector128.Create(generatorNibbles.AsSpan(i * 16, 16));
                var highNibbles = Vector128.Create(generatorNibbles.AsSpan((vectorCount + i) * 16, 16));
                var product = Vector128.Shuffle(lowProducts, lowNibbles) ^ Vector128.Shuffle(highProducts, highNibbles);
                remainder[i] = GaloisField.ShiftLeft(remainder[i]).WithElement(15, next) ^ product;
            }
        }

        var bytes = unsafe(MemoryMarshal.AsBytes(remainder));
        for (var i = 0; i < errorCorrection.Length; i++)
        {
            errorCorrection[i] = bytes[i];
        }
    }

    // In the fields of 1024 and 4096 elements, whose elements have 3 nibbles, the product of the generator by the factor
    // is the XOR of its products by the 3 nibbles of the factor. The products of the generator by the 16 values of each
    // nibble are rows of a table, so each step XORs 3 rows into the remainder, 8 coefficients at a time. The remainder
    // after the codeword i is window[i + 1 .. i + 1 + degree]: each step drops its first coefficient, which is the shift
    // of the division, instead of moving the others.
    private void ComputeErrorCorrectionWithRows(ReadOnlySpan<int> data, Span<int> errorCorrection)
    {
        const int NibbleCount = 3;
        var degree = errorCorrection.Length;
        var stride = (degree + Vector128<ushort>.Count - 1) & ~(Vector128<ushort>.Count - 1);
        var generator = GetGenerator(degree);

        // rows[(((nibble * 16) + value) * stride) + j] is generator[j + 1] * (value << (4 * nibble)), and the padding is 0
        var rowsLength = NibbleCount * 16 * stride;
        var windowLength = data.Length + stride;
        var buffer = ArrayPool<ushort>.Shared.Rent(rowsLength + windowLength);
        var rows = buffer.AsSpan(0, rowsLength);
        var window = buffer.AsSpan(rowsLength, windowLength);
        buffer.AsSpan(0, rowsLength + windowLength).Clear();
        for (var nibble = 0; nibble < NibbleCount; nibble++)
        {
            for (var value = 1; value < 16 && (value << (4 * nibble)) < Size; value++)
            {
                var row = rows.Slice(((nibble * 16) + value) * stride, degree);
                for (var j = 0; j < row.Length; j++)
                {
                    row[j] = (ushort)Multiply(generator[j + 1], value << (4 * nibble));
                }
            }
        }

        for (var i = 0; i < data.Length; i++)
        {
            var factor = data[i] ^ window[i];
            var row0 = rows.Slice((factor & 0xF) * stride, stride);
            var row1 = rows.Slice((16 + ((factor >> 4) & 0xF)) * stride, stride);
            var row2 = rows.Slice((32 + ((factor >> 8) & 0xF)) * stride, stride);
            var remainder = window.Slice(i + 1, stride);
            for (var j = 0; j < remainder.Length; j += Vector128<ushort>.Count)
            {
                var value = Vector128.Create(remainder[j..]) ^ Vector128.Create(row0[j..]) ^ Vector128.Create(row1[j..]) ^ Vector128.Create(row2[j..]);
                value.CopyTo(remainder[j..]);
            }
        }

        var result = window.Slice(data.Length, degree);
        for (var i = 0; i < result.Length; i++)
        {
            errorCorrection[i] = result[i];
        }

        ArrayPool<ushort>.Shared.Return(buffer);
    }

    private byte[] GetGeneratorNibbles(int degree)
    {
        if (Volatile.Read(ref _generatorNibbles[degree]) is { } cached)
            return cached;

        var generator = GetGenerator(degree);
        var stride = (degree + Vector128<byte>.Count - 1) & ~(Vector128<byte>.Count - 1);
        var nibbles = new byte[2 * stride];
        for (var j = 0; j < degree; j++)
        {
            nibbles[j] = (byte)(generator[j + 1] & 0xF);
            nibbles[stride + j] = (byte)(generator[j + 1] >> 4);
        }

        Volatile.Write(ref _generatorNibbles[degree], nibbles);
        return nibbles;
    }

    // The logarithms of the coefficients of the generator after the first one, or ZeroLogarithm for 0
    private int[] GetGeneratorLogarithms(int degree)
    {
        if (degree < _generatorLogarithms.Length && Volatile.Read(ref _generatorLogarithms[degree]) is { } cached)
            return cached;

        var generator = GetGenerator(degree);
        var logarithms = new int[degree];
        for (var j = 0; j < logarithms.Length; j++)
        {
            logarithms[j] = _log[generator[j + 1]];
        }

        if (degree < _generatorLogarithms.Length)
        {
            Volatile.Write(ref _generatorLogarithms[degree], logarithms);
        }

        return logarithms;
    }

    // (x - α^1)(x - α^2)...(x - α^degree), coefficients highest degree first
    private int[] GetGenerator(int degree)
    {
        if (degree < _generators.Length && Volatile.Read(ref _generators[degree]) is { } cached)
            return cached;

        var polynomial = new int[] { 1 };
        for (var i = 1; i <= degree; i++)
        {
            var next = new int[polynomial.Length + 1];
            var root = _exp[i % (Size - 1)];
            for (var j = 0; j < polynomial.Length; j++)
            {
                next[j] ^= polynomial[j];
                next[j + 1] ^= Multiply(polynomial[j], root);
            }

            polynomial = next;
        }

        if (degree < _generators.Length)
        {
            Volatile.Write(ref _generators[degree], polynomial);
        }

        return polynomial;
    }
}
