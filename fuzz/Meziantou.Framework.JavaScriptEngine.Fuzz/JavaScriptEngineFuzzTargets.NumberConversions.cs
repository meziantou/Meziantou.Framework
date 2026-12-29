using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The conversions between numbers and texts are checked with exact integers: a text of toFixed, toExponential or
/// toPrecision is the closest to the number (the larger one when two are as close), the shortest text gives the number
/// back and no shorter one does, and parseInt gives the double that is the closest to the integer.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const string NumberConversionsScript = """
        [x.toExponential(digits), x.toPrecision(digits + 1), Math.abs(x) < 1e21 ? x.toFixed(digits) : "", x.toExponential(), String(x),
         [x, "a", x, , x].join("|") === `${x}|a|${x}||${x}` && new Float64Array([x, x]).join() === x + "," + x].join(" ")
        """;

    private static IEnumerable<(string Name, byte[] Data)> GetNumberConversionsSeeds()
    {
        // The limits of the computation in 128 bits, numbers rounded to a power of ten, halves, and the extreme numbers
        double[] values = [0, -0.0, 1.5, 2.5, -1023.5, 9.995, 99.95, 0.00099995, 1e-7, 1e-20, 1.0000000000000001e-20, 1e22, 1e23, 1e38, 1.0000000000000001e38, 123456789012345680000d, 1e21, 5e-324, double.MaxValue, 4503599627370497.5, 9007199254740992, 2.9802322387695312e-8];
        for (var i = 0; i < values.Length; i++)
        {
            foreach (var digits in new byte[] { 0, 2, 18, 19, 99 })
            {
                var data = new byte[9];
                data[0] = digits;
                BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(1), values[i]);
                yield return ($"number-conversions-{i.ToString(CultureInfo.InvariantCulture)}-{digits.ToString(CultureInfo.InvariantCulture)}", data);
            }
        }
    }

    // The bytes: the number of digits, then the number
    [FuzzTarget("javascript-number-conversions", MaxLength = 9)]
    [FuzzSeedSource(nameof(GetNumberConversionsSeeds))]
    internal static void NumberConversions(ReadOnlySpan<byte> data)
    {
        if (data.Length < 9)
            return;

        var digits = data[0] % 100;
        var value = BinaryPrimitives.ReadDoubleLittleEndian(data[1..]);
        if (!double.IsFinite(value))
            return;

        using var engine = new JsEngine(new JsEngineOptions { TimeZone = "UTC" });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("x", value);
            realm.GlobalObject.SetProperty("digits", digits);
        }

        var texts = realm.Execute(NumberConversionsScript).AsString().Split(' ');
        CheckClosestText(value, texts[0], digits);
        FuzzAssert.Equal(GetSignificantDigits(texts[0]), GetSignificantDigits(texts[1]), "toPrecision and toExponential write other digits");
        FuzzAssert.Equal(Parse(texts[0]), Parse(texts[1]), "toPrecision and toExponential write other numbers");
        if (texts[2].Length > 0)
        {
            FuzzAssert.Equal(digits, texts[2].Contains('.', StringComparison.Ordinal) ? texts[2].Length - texts[2].IndexOf('.', StringComparison.Ordinal) - 1 : 0, "The digits of toFixed");
            CheckClosestText(value, texts[2], digits);
        }

        FuzzAssert.Equal(value, Parse(texts[3]), "toExponential does not give the number back");
        FuzzAssert.Equal(value, Parse(texts[4]), "toString does not give the number back");
        FuzzAssert.Equal(GetSignificantDigits(texts[3]).TrimEnd('0'), GetSignificantDigits(texts[4]).TrimEnd('0'), "toString and toExponential write other digits");
        FuzzAssert.Equal("true", texts[5], "join");

        var shortestLength = GetSignificantDigits(texts[3]).Length;
        if (shortestLength > 1)
        {
            var shorter = realm.Execute("x.toExponential(" + (shortestLength - 2).ToString(CultureInfo.InvariantCulture) + ")").AsString();
            FuzzAssert.True(Parse(shorter) != value, "A shorter text gives the number back");
        }

        static double Parse(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetParseIntegerSeeds()
    {
        foreach (var radix in new[] { 2, 3, 7, 8, 10, 16, 32, 36 })
        {
            foreach (var bits in new[] { 47, 53, 64, 128, 1023 })
            {
                // Halfway between two doubles, and the next integer
                var value = (BigInteger.One << bits) + (bits < 53 ? BigInteger.Zero : BigInteger.One << (bits - 53));
                for (var delta = 0; delta <= 1; delta++)
                {
                    var digits = new List<byte>();
                    for (var remaining = value + delta; !remaining.IsZero; remaining /= radix)
                        digits.Add((byte)(int)(remaining % radix));

                    digits.Add((byte)(radix - 2));
                    digits.Reverse();
                    yield return ($"parse-integer-{radix.ToString(CultureInfo.InvariantCulture)}-{bits.ToString(CultureInfo.InvariantCulture)}-{delta.ToString(CultureInfo.InvariantCulture)}", [.. digits]);
                }
            }
        }
    }

    // The bytes: the radix, then the digits
    [FuzzTarget("javascript-parse-integer", MaxLength = 1200)]
    [FuzzSeedSource(nameof(GetParseIntegerSeeds))]
    internal static void ParseInteger(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return;

        var radix = 2 + (data[0] % 35);
        var value = BigInteger.Zero;
        var builder = new StringBuilder();
        foreach (var b in data[1..])
        {
            var digit = b % radix;
            value = (value * radix) + digit;
            builder.Append((b >= 128 ? "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ" : "0123456789abcdefghijklmnopqrstuvwxyz")[digit]);
        }

        using var engine = new JsEngine(new JsEngineOptions { TimeZone = "UTC" });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("text", builder.ToString());
            realm.GlobalObject.SetProperty("radix", radix);
        }

        var expected = double.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        FuzzAssert.Equal(expected, realm.Execute("parseInt(text, radix)").AsNumber(), "parseInt");
        FuzzAssert.Equal(-expected, realm.Execute("parseInt(' -' + text + '_1', radix)").AsNumber(), "parseInt with other characters");
        var prefix = radix switch { 2 => "0b", 8 => "0o", 16 => "0x", _ => null };
        if (prefix is not null)
        {
            FuzzAssert.Equal(expected, realm.Execute("Number('" + prefix + "' + text)").AsNumber(), "Number");
            FuzzAssert.Equal(expected, realm.Execute(prefix + builder).AsNumber(), "Literal");
        }
    }

    private static string GetSignificantDigits(string text)
    {
        var exponentIndex = text.IndexOf('e', StringComparison.Ordinal);
        var digits = (exponentIndex < 0 ? text : text[..exponentIndex]).Replace("-", "", StringComparison.Ordinal).Replace(".", "", StringComparison.Ordinal);
        var significant = digits.TrimStart('0');
        return significant.Length == 0 ? "0" : significant;
    }

    /// <summary>Checks that no other text with this number of digits after the point is closer to the number.</summary>
    private static void CheckClosestText(double value, string text, int fractionDigits)
    {
        FuzzAssert.Equal(value < 0, text[0] == '-', "The sign");
        var exponentIndex = text.IndexOf('e', StringComparison.Ordinal);
        var exponent = (exponentIndex < 0 ? 0 : int.Parse(text.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)) - fractionDigits;
        var integer = BigInteger.Parse(GetSignificantDigits(text), CultureInfo.InvariantCulture);

        // |value| is significand * 2^binaryExponent and the text is integer * 10^exponent: both are multiplied by the powers
        // that make them integers. A difference of half a unit is accepted only when the text is the larger one
        var bits = BitConverter.DoubleToInt64Bits(value);
        var biasedExponent = (int)((bits >> 52) & 0x7FF);
        BigInteger significand = (bits & 0xF_FFFF_FFFF_FFFF) | (biasedExponent == 0 ? 0 : 1L << 52);
        var binaryExponent = Math.Max(biasedExponent, 1) - 1075;
        var unit = (BigInteger.One << Math.Max(-binaryExponent, 0)) * BigInteger.Pow(10, Math.Max(exponent, 0));
        var exact = (significand << Math.Max(binaryExponent, 0)) * BigInteger.Pow(10, Math.Max(-exponent, 0));
        var difference = 2 * (exact - (integer * unit));
        FuzzAssert.True((difference - unit).Sign < 0, "The text is too small");
        FuzzAssert.True((difference + unit).Sign >= 0, "The text is too large");
    }
}
