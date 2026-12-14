using System.Buffers.Binary;
using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Svg.Animations;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the arithmetic of the times of the SVG animations: the input is two numbers of seconds and a repeat count
/// (binary64). The sums, the differences and the finite repetitions of finite times are finite and ordered, whatever their size:
/// a time that overflows must not become indefinite.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    [FuzzTarget("webplatform-smil-time")]
    [FuzzSeedSource(nameof(GetSmilTimeSeeds))]
    public static void SmilTimeArithmetic(ReadOnlySpan<byte> data)
    {
        if (data.Length < 24)
            return;

        var x = BinaryPrimitives.ReadDoubleLittleEndian(data);
        var y = BinaryPrimitives.ReadDoubleLittleEndian(data[8..]);
        var count = BinaryPrimitives.ReadDoubleLittleEndian(data[16..]);
        var a = SmilTime.FromSeconds(x);
        var b = SmilTime.FromSeconds(y);
        FuzzAssert.Equal(double.IsNaN(x), a.IsUnresolved, $"Only NaN is unresolved: {x}");
        FuzzAssert.Equal(double.IsPositiveInfinity(x), a.IsIndefinite, $"Only the infinity is indefinite: {x}");
        if (double.IsNaN(x) || double.IsNaN(y))
            return;

        FuzzAssert.True(x > y || a <= b, $"The order of {x} and {y} is not preserved");
        if (!a.IsFinite || !b.IsFinite)
            return;

        var sum = a + b;
        FuzzAssert.True(sum.IsFinite, $"The sum of {a} and {b} is not finite");
        FuzzAssert.True(sum == b + a, $"The sum of {a} and {b} depends on their order");
        FuzzAssert.True(b < SmilTime.Zero || sum >= a, $"The sum of {a} and {b} is before {a}");
        FuzzAssert.True((a - b).IsFinite, $"The difference of {a} and {b} is not finite");
        FuzzAssert.True(a < b || a - b >= SmilTime.Zero, $"The difference of {a} and {b} is negative");
        FuzzAssert.True((-a).IsFinite, $"The opposite of {a} is not finite");
        if (double.IsFinite(count) && count >= 0)
        {
            FuzzAssert.True(a.Repeat(count).IsFinite, $"{a} repeated {count} times is not finite");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSmilTimeSeeds()
    {
        (double X, double Y, double Count)[] values =
        [
            (0, 0, 0),
            (1, 2, 3),
            (-1, 1.5, 0.5),
            (3e38, 3e38, 2),
            (-3e38, -3e38, 2),
            (9e12, 9e12, 1e300),
            (-3e38, -0.000001, 1),
            (3e38, 0.000001, 1),
            (double.MaxValue, double.MaxValue, double.MaxValue),
            (double.PositiveInfinity, 1, 1),
            (double.NegativeInfinity, -1, 1),
            (double.NaN, 1, double.PositiveInfinity),
        ];

        for (var i = 0; i < values.Length; i++)
        {
            var bytes = new byte[24];
            BinaryPrimitives.WriteDoubleLittleEndian(bytes, values[i].X);
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(8), values[i].Y);
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(16), values[i].Count);
            yield return ("smil-time-" + i.ToString(CultureInfo.InvariantCulture), bytes);
        }
    }
}
