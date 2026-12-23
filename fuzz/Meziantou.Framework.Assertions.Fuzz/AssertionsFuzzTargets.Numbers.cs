using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Assertions.Fuzz;

/// <summary>
/// <c>assertions-numbers</c>: two numbers of any types are compared directly, then as the items of unordered collections, as
/// the items of sets and as the keys of dictionaries, which are found by their hash code. Every comparison gives the same
/// result.
/// </summary>
/// <remarks>
/// The input starts with the types of the two numbers, the kind of number the input holds and the number of trailing zeros
/// of the second number when it is a decimal. The next 16 bytes are the number. Both numbers are converted from it, so they
/// are often equal. The 16 bytes after them, if any, are the number the second one is converted from.
/// </remarks>
public static partial class AssertionsFuzzTargets
{
    private const int NumberLength = 16;

    [FuzzTarget("assertions-numbers", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetNumberSeeds))]
    internal static void Numbers(byte expectedType, byte actualType, byte kind, byte trailingZeros, ReadOnlySpan<byte> data)
    {
        Span<byte> bits = stackalloc byte[2 * NumberLength];
        bits.Clear();
        data[..Math.Min(data.Length, bits.Length)].CopyTo(bits);
        var hasOtherNumber = data.Length > NumberLength;

        var expected = CreateNumber(bits[..NumberLength], kind, expectedType, trailingZeros: 0);
        var actual = CreateNumber(hasOtherNumber ? bits[NumberLength..] : bits[..NumberLength], kind, actualType, trailingZeros % 8);
        var description = $"{expected.GetType().Name} {FuzzAssert.Format(expected)} and {actual.GetType().Name} {FuzzAssert.Format(actual)}";
        var ignoreOrder = new EquivalentOptions { IgnoreCollectionOrder = true };

        var result = Passes(() => Assert.Equal(expected, actual));
        FuzzAssert.Equal(result, Passes(() => Assert.Equal(actual, expected)), $"Equal of {description}, exchanged");
        FuzzAssert.Equal(result, Passes(() => Assert.EqualUnordered(new[] { "a", expected }, new[] { actual, "a" })), $"EqualUnordered of {description}");
        FuzzAssert.Equal(result, Passes(() => Assert.Equivalent(expected, actual)), $"Equivalent of {description}");
        FuzzAssert.Equal(result, Passes(() => Assert.Equivalent(new[] { "a", expected }, new[] { actual, "a" }, ignoreOrder)), $"Equivalent of the unordered items {description}");
        FuzzAssert.Equal(result, Passes(() => Assert.Equivalent(new HashSet<object> { "a", expected }, new HashSet<object> { actual, "a" })), $"Equivalent of the sets of {description}");
        FuzzAssert.Equal(result, Passes(() => Assert.Equivalent(new Dictionary<object, int> { ["a"] = 0, [expected] = 1 }, new Dictionary<object, int> { [actual] = 1, ["a"] = 0 })), $"Equivalent of the dictionary keys {description}");
    }

    private static object CreateNumber(ReadOnlySpan<byte> bits, byte kind, byte type, int trailingZeros)
    {
        return (kind % 4) switch
        {
            0 => ConvertNumber(BinaryPrimitives.ReadInt128LittleEndian(bits), type, trailingZeros),
            1 => ConvertNumber(BinaryPrimitives.ReadInt64LittleEndian(bits), type, trailingZeros),
            2 => ConvertNumber(BinaryPrimitives.ReadDoubleLittleEndian(bits), type, trailingZeros),
            _ => ConvertNumber(new decimal(BinaryPrimitives.ReadInt32LittleEndian(bits), BinaryPrimitives.ReadInt32LittleEndian(bits[4..]), BinaryPrimitives.ReadInt32LittleEndian(bits[8..]), isNegative: bits[12] % 2 is not 0, scale: (byte)(bits[13] % 29)), type, trailingZeros),
        };
    }

    private static object ConvertNumber<T>(T value, byte type, int trailingZeros)
        where T : struct, INumberBase<T>
    {
        return (type % 18) switch
        {
            0 => To<sbyte>(value),
            1 => To<byte>(value),
            2 => To<short>(value),
            3 => To<ushort>(value),
            4 => To<int>(value),
            5 => To<uint>(value),
            6 => To<long>(value),
            7 => To<ulong>(value),
            8 => To<nint>(value),
            9 => To<nuint>(value),
            10 => To<Int128>(value),
            11 => To<UInt128>(value),
            12 => To<BigInteger>(value),
            13 => To<Half>(value),
            14 => To<float>(value),
            15 => To<double>(value),
            16 => To<NFloat>(value),
            _ => To<decimal>(value) is decimal number ? AddTrailingZeros(number, trailingZeros) : value,
        };

        // The number keeps its type when the other one cannot hold it
        static object To<TOther>(T value)
            where TOther : INumberBase<TOther>
        {
            try
            {
                return TOther.CreateChecked(value);
            }
            catch (OverflowException)
            {
                return value;
            }
        }

        // 1.0m equals 1m, but it is not stored the same way
        static decimal AddTrailingZeros(decimal value, int count)
        {
            for (var i = 0; i < count && value.Scale < 28 && Math.Abs(value) < decimal.MaxValue / 10; i++)
            {
                value *= 1.0m;
            }

            return value;
        }
    }

    /// <summary>The numbers of the unit tests (AssertEqualTests, AssertEqualByStructureTests): large integers that a double rounds, and special values.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds()
    {
        const byte Int64Type = 6;
        const byte Int128Type = 10;
        const byte SingleType = 14;
        const byte DoubleType = 15;
        const byte DecimalType = 17;

        yield return Seed("large-decimals", DecimalType, DecimalType, 1, BitConverter.GetBytes(123_456_789_012_345_678L));
        yield return Seed("large-integers", Int64Type, DecimalType, 1, BitConverter.GetBytes(long.MaxValue));
        yield return Seed("larger-integers", Int128Type, DecimalType, 0, [.. BitConverter.GetBytes(ulong.MaxValue), 1]);
        yield return Seed("rounded-integer", Int64Type, DoubleType, 1, BitConverter.GetBytes((1L << 53) + 1));
        yield return Seed("fraction", DoubleType, DecimalType, 2, BitConverter.GetBytes(0.1));
        yield return Seed("decimal-fraction", DecimalType, DoubleType, 3, [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1]);
        yield return Seed("nan", DoubleType, SingleType, 2, BitConverter.GetBytes(double.NaN));
        yield return Seed("negative-zero", DoubleType, Int64Type, 2, BitConverter.GetBytes(-0.0));
        yield return Seed("negative", Int64Type, Int128Type, 1, BitConverter.GetBytes(-1L));
        yield return Seed("different", Int64Type, Int64Type, 1, [1, .. new byte[15], 2]);

        static (string Name, byte[] Data) Seed(string name, byte expectedType, byte actualType, byte kind, byte[] number) => ($"number-{name}", [expectedType, actualType, kind, 2, .. number]);
    }
}
