using System.Globalization;
using System.Numerics;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The division of two large BigInt values is split into parts when a limit applies. The values are sums of powers of two
/// read from the input, so that a short input creates long runs of zeros and ones, for which the estimates of the
/// quotient must be corrected. The quotient and the remainder are checked with a product, which another algorithm computes.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // Above the size of the values that are divided at once (2^21 bits), and small enough for a fast input
    private const int BigIntDivisionMaxBits = 5_000_000;

    private static IEnumerable<(string Name, byte[] Data)> GetBigIntDivisionSeeds()
    {
        // The shift of the highest bit of each value: a divisor that is small, around half of the dividend, or almost as long
        foreach (var (dividend, divisor) in new[] { (2_097_153, 40), (4_900_000, 1_048_577), (4_900_000, 2_450_000), (4_900_000, 2_450_040), (4_900_000, 3_600_000), (4_900_000, 4_899_990) })
        {
            yield return ($"bigint-division-{dividend.ToString(CultureInfo.InvariantCulture)}-{divisor.ToString(CultureInfo.InvariantCulture)}", [2, .. Term(dividend, negative: false), .. Term(0, negative: true), 3, .. Term(divisor, negative: false), .. Term(divisor / 2, negative: false), .. Term(0, negative: true)]);
        }

        static byte[] Term(int shift, bool negative) => [(byte)shift, (byte)(shift >> 8), (byte)((shift >> 16) | (negative ? 0x80 : 0))];
    }

    // The bytes: for each value, the number of terms, then the terms (a shift on 23 bits, and a sign)
    [FuzzTarget("javascript-bigint-division", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetBigIntDivisionSeeds))]
    internal static void BigIntDivision(ReadOnlySpan<byte> data)
    {
        var dividend = ReadBigIntOfTerms(ref data);
        var divisor = ReadBigIntOfTerms(ref data);
        if (divisor.IsZero)
            return;

        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token, TimeZone = "UTC" });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("x", JsValue.FromBigInt(dividend));
            realm.GlobalObject.SetProperty("y", JsValue.FromBigInt(divisor));
        }

        var quotient = realm.Execute("x / y").AsBigInt();
        var remainder = realm.Execute("x % y").AsBigInt();

        // Signs of differences, and not comparisons: the fuzzer formats the operands of the comparisons to decimal, which
        // takes minutes for these values on .NET 10
        FuzzAssert.True(((quotient * divisor) + remainder - dividend).IsZero, "The dividend is not quotient * divisor + remainder");
        FuzzAssert.True((BigInteger.Abs(remainder) - BigInteger.Abs(divisor)).Sign < 0, "The remainder is not smaller than the divisor");
        FuzzAssert.True(remainder.IsZero || remainder.Sign == dividend.Sign, "The remainder does not have the sign of the dividend");
    }

    private static BigInteger ReadBigIntOfTerms(ref ReadOnlySpan<byte> data)
    {
        var result = BigInteger.Zero;
        var count = FuzzReader.ReadByte(ref data) % 8;
        for (var i = 0; i < count && !data.IsEmpty; i++)
        {
            var shift = FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8);
            var high = FuzzReader.ReadByte(ref data);
            shift |= (high & 0x7F) << 16;
            var term = BigInteger.One << (shift % BigIntDivisionMaxBits);
            result += (high & 0x80) != 0 ? -term : term;
        }

        return result;
    }
}
