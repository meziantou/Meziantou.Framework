using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The decimal literals of thousands of characters are shortened before the runtime parses them, so that the limits are
/// checked while they are read: the number is the one the runtime reads from the whole literal.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private static IEnumerable<(string Name, byte[] Data)> GetLongNumberSeeds()
    {
        yield return ("long-number-integer", [0, 200, 0, .. "12345"u8]);
        yield return ("long-number-zeros", [1, 200, 0, .. "0.15e30"u8]);
        yield return ("long-number-halfway", [54, 255, 0, .. "1.00000000000000011102230246251565404236316680908203125"u8, .. "1"u8]);
        yield return ("long-number-exponent", [2, 180, 5, .. "17e-5700"u8]);
        yield return ("long-number-subnormal", [1, 140, 0, .. "2e-4800"u8]);
    }

    // The bytes: the position of the repeated digit, the number of times it is repeated (in groups of 32), its value, then the literal
    [FuzzTarget("javascript-long-numbers", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetLongNumberSeeds))]
    internal static void LongNumbers(ReadOnlySpan<byte> data)
    {
        var position = FuzzReader.ReadByte(ref data);
        var count = FuzzReader.ReadByte(ref data) * 32;
        var digit = (char)('0' + (FuzzReader.ReadByte(ref data) % 10));
        var builder = new StringBuilder();
        foreach (var value in data)
        {
            builder.Append("0123456789.eE+-"[value is >= (byte)'0' and <= (byte)'9' ? value - '0' : value == '.' ? 10 : value == 'e' ? 11 : value == '-' ? 14 : value % 15]);
        }

        builder.Insert(Math.Min(position, builder.Length), new string(digit, count));
        if (builder.Length == 0)
            return;

        var literal = builder.ToString();
        var actual = NumberParsing.StringToNumber(literal);
        if (double.IsNaN(actual))
            return;

        var expected = double.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture);
        FuzzAssert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(actual), $"The number of {literal} is not the one of the runtime");
    }
}
