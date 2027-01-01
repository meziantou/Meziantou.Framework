using System.Buffers.Binary;
using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// Math.expm1 and Math.log1p agree with Math.exp and Math.log: they are finite for the same numbers, have the sign of their
/// argument, and give the same result for the large numbers, where 1 is less than the precision of the numbers.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // The functions are computed in a few operations, each one rounded
    private const double MathTolerance = 1e-14;

    private static IEnumerable<(string Name, byte[] Data)> GetMathFunctionsSeeds()
    {
        // The small numbers, the limits of the domains, the limits of the large numbers, and the numbers of the largest results
        double[] values =
        [
            0, -0.0, 5e-324, 1e-10, -1e-10, 1, -2, -0.5, -1, double.BitIncrement(-1), double.BitDecrement(-1), -40, -1000, 1000,
            64, double.BitIncrement(64), double.BitDecrement(64), 703, 705, 709.78, 710, 9007199254740992, 9007199254740991, 9007199254740994,
            1e305, 1e308, double.MaxValue, double.MinValue, double.PositiveInfinity, double.NegativeInfinity, double.NaN,
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var data = new byte[sizeof(double)];
            BinaryPrimitives.WriteDoubleLittleEndian(data, values[i]);
            yield return ("math-functions-" + i.ToString(CultureInfo.InvariantCulture), data);
        }
    }

    // The bytes: the number
    [FuzzTarget("javascript-math", MaxLength = sizeof(double))]
    [FuzzSeedSource(nameof(GetMathFunctionsSeeds))]
    internal static void MathFunctions(ReadOnlySpan<byte> data)
    {
        if (data.Length < sizeof(double))
            return;

        var value = BinaryPrimitives.ReadDoubleLittleEndian(data);
        using var engine = new JsEngine(new JsEngineOptions { TimeZone = "UTC" });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("x", value);
        }

        var exp = realm.Execute("Math.exp(x)").AsNumber();
        var expm1 = realm.Execute("Math.expm1(x)").AsNumber();
        var log1p = realm.Execute("Math.log1p(x)").AsNumber();
        if (double.IsNaN(value))
        {
            FuzzAssert.True(double.IsNaN(expm1) && double.IsNaN(log1p), "A function of NaN is not NaN");
            return;
        }

        CheckSign(value, expm1, "expm1");
        FuzzAssert.Equal(double.IsFinite(exp), double.IsFinite(expm1), "expm1 and exp are not finite for the same numbers");
        FuzzAssert.True(expm1 >= -1, "expm1 is less than -1");
        if (value > 64)
        {
            FuzzAssert.Equal(exp, expm1, "expm1 and exp of a large number");
        }
        else
        {
            FuzzAssert.True(Math.Abs(expm1 - (exp - 1)) <= MathTolerance * Math.Max(1, exp), $"expm1 is {expm1}, but exp is {exp}");
        }

        if (value < -1)
        {
            FuzzAssert.True(double.IsNaN(log1p), "log1p of a number less than -1 is not NaN");
            return;
        }

        CheckSign(value, log1p, "log1p");
        FuzzAssert.Equal(double.IsFinite(value) && value != -1, double.IsFinite(log1p), "log1p is not finite for the numbers greater than -1");
        if (value >= 9007199254740992)
        {
            FuzzAssert.Equal(realm.Execute("Math.log(x)").AsNumber(), log1p, "log1p and log of a large number");
        }
        else if (value != -1)
        {
            var log = realm.Execute("Math.log(1 + x)").AsNumber();
            FuzzAssert.True(Math.Abs(log1p - log) <= MathTolerance * Math.Max(1, Math.Abs(log)), $"log1p is {log1p}, but log(1 + x) is {log}");
        }

        static void CheckSign(double value, double result, string name)
        {
            FuzzAssert.True(Math.Sign(value) == Math.Sign(result) && double.IsNegative(value) == double.IsNegative(result), $"{name} is {result}, which does not have the sign of {value}");
        }
    }
}
