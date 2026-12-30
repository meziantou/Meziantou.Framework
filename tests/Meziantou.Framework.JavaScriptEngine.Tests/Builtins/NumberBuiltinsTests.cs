using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using Meziantou.Framework.JavaScriptEngine.Parsing;
using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

public sealed class NumberBuiltinsTests
{
    // The expected values are the outputs of Node.js (V8)
    [Theory]
    [InlineData(1e21, 2, "1e+21")]
    [InlineData(1000000000000000128, 0, "1000000000000000128")]
    [InlineData(0.5, 0, "1")]
    [InlineData(1.5, 0, "2")]
    [InlineData(2.5, 0, "3")]
    [InlineData(-1.5, 0, "-2")]
    [InlineData(1.005, 2, "1.00")]
    [InlineData(1.45, 1, "1.4")]
    [InlineData(-0.0, 2, "0.00")]
    [InlineData(-0.0000001, 2, "-0.00")]
    [InlineData(0.000001, 7, "0.0000010")]
    [InlineData(123.456, 100, "123.4560000000000030695446184836328029632568359375000000000000000000000000000000000000000000000000000000")]
    [InlineData(5e-324, 100, "0.0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData(double.NaN, 2, "NaN")]
    [InlineData(double.NegativeInfinity, 2, "-Infinity")]
    [InlineData(0.1, 19, "0.1000000000000000056")]
    [InlineData(0.1, 20, "0.10000000000000000555")]
    [InlineData(12345.6789, 19, "12345.6789000000007945346")]
    [InlineData(1e-20, 19, "0.0000000000000000000")]
    [InlineData(1e-30, 19, "0.0000000000000000000")]
    [InlineData(2.5e-15, 19, "0.0000000000000025000")]
    [InlineData(99.995, 2, "100.00")]
    [InlineData(8.345, 2, "8.35")]
    [InlineData(1.255, 2, "1.25")]
    [InlineData(4503599627370495.5, 0, "4503599627370496")]
    [InlineData(0.30000000000000004, 17, "0.30000000000000004")]
    public void ToFixed(double value, int fractionDigits, string expected)
    {
        using var realm = new TestRealm();
        Assert.Equal(expected, realm.CallWithThis(value, "Number.prototype.toFixed", fractionDigits).AsString());
    }

    [Theory]
    [InlineData(0.0, null, "0e+0")]
    [InlineData(0.0, 2, "0.00e+0")]
    [InlineData(123456.0, 2, "1.23e+5")]
    [InlineData(1.25, 1, "1.3e+0")]
    [InlineData(1.35, 1, "1.4e+0")]
    [InlineData(5e-324, null, "5e-324")]
    [InlineData(1.7976931348623157e308, 20, "1.79769313486231570815e+308")]
    [InlineData(-6.9e-11, 4, "-6.9000e-11")]
    [InlineData(123.456, null, "1.23456e+2")]
    public void ToExponential(double value, int? fractionDigits, string expected)
    {
        using var realm = new TestRealm();
        var result = fractionDigits is { } f ? realm.CallWithThis(value, "Number.prototype.toExponential", f) : realm.CallWithThis(value, "Number.prototype.toExponential");
        Assert.Equal(expected, result.AsString());
    }

    [Theory]
    [InlineData(0.0, 1, "0")]
    [InlineData(0.0, 5, "0.0000")]
    [InlineData(123.456, 4, "123.5")]
    [InlineData(0.000001234, 2, "0.0000012")]
    [InlineData(0.0000001234, 2, "1.2e-7")]
    [InlineData(123456789.0, 3, "1.23e+8")]
    [InlineData(1e21, 3, "1.00e+21")]
    [InlineData(25.0, 1, "3e+1")]
    [InlineData(35.0, 1, "4e+1")]
    [InlineData(-1.5, 1, "-2")]
    [InlineData(1e-21, 7, "1.000000e-21")]
    [InlineData(1e-21, 16, "9.999999999999999e-22")]
    [InlineData(1e-21, 21, "9.99999999999999907537e-22")]
    [InlineData(5e-324, 100, "4.940656458412465441765687928682213723650598026143247644255856825006755072702087518652998363616359924e-324")]
    public void ToPrecision(double value, int precision, string expected)
    {
        using var realm = new TestRealm();
        Assert.Equal(expected, realm.CallWithThis(value, "Number.prototype.toPrecision", precision).AsString());
    }

    [Theory]
    [InlineData(255.0, 16, "ff")]
    [InlineData(-255.0, 2, "-11111111")]
    [InlineData(0.5, 2, "0.1")]
    [InlineData(0.1, 3, "0.0022002200220022002200220022002201")]
    [InlineData(Math.PI, 36, "3.53i5ab8p5f")]
    [InlineData(1e21, 36, "5v1j4f4ds7c000")]
    [InlineData(1152921504608081664.0, 7, "2031000661631354426200")]
    [InlineData(-0.0, 2, "0")]
    [InlineData(0.000001, 16, "0.000010c6f7a0b5ed8d")]
    [InlineData(1.7976931348623157e308, 36, "1a1e4vngaiqo0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData(double.NaN, 36, "NaN")]
    [InlineData(double.PositiveInfinity, 2, "Infinity")]
    [InlineData(123.456, 10, "123.456")]
    [InlineData(2.9802322387695312e-8, 10, "2.9802322387695312e-8")]
    [InlineData(4.1045368012983762e-289, 10, "4.1045368012983762e-289")]
    [InlineData(-2.9802322387695312e-8, 10, "-2.9802322387695312e-8")]
    public void ToStringRadix(double value, int radix, string expected)
    {
        using var realm = new TestRealm();
        Assert.Equal(expected, realm.CallWithThis(value, "Number.prototype.toString", radix).AsString());
    }

    // The powers of two are the numbers whose previous number is closer than the next one: the shortest digits are the
    // hardest to get right (.NET 10 gets 2^-25 and 2^-958 wrong)
    [Fact]
    public void ToStringPowersOfTwoRoundTrip()
    {
        for (var exponent = -1074; exponent <= 1023; exponent++)
        {
            var value = Math.ScaleB(1, exponent);
            var text = NumberFormatting.ToString(value);
            Assert.Equal(BitConverter.DoubleToUInt64Bits(value), BitConverter.DoubleToUInt64Bits(NumberParsing.StringToNumber(text)), "2^" + exponent.ToString(CultureInfo.InvariantCulture) + " is " + text);
        }
    }

    // Number::toString(x, 10) through each path: String(x), the concatenations and the template literals
    [Theory]
    [InlineData(0.0, "0")]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    [InlineData(double.NegativeInfinity, "-Infinity")]
    [InlineData(1.0, "1")]
    [InlineData(1023.0, "1023")]
    [InlineData(1024.0, "1024")]
    [InlineData(-1.0, "-1")]
    [InlineData(1.5, "1.5")]
    [InlineData(-1.5, "-1.5")]
    [InlineData(0.1 + 0.2, "0.30000000000000004")]
    [InlineData(123.456, "123.456")]
    [InlineData(9007199254740991.0, "9007199254740991")]
    [InlineData(9007199254740992.0, "9007199254740992")]
    [InlineData(-9007199254740994.0, "-9007199254740994")]
    [InlineData(1e20, "100000000000000000000")]
    [InlineData(123456789012345680000.0, "123456789012345680000")]
    [InlineData(1e21, "1e+21")]
    [InlineData(-1.5e21, "-1.5e+21")]
    [InlineData(0.000001, "0.000001")]
    [InlineData(0.0000012345, "0.0000012345")]
    [InlineData(-0.0000012345678901234567, "-0.0000012345678901234567")]
    [InlineData(1e-7, "1e-7")]
    [InlineData(1.2345e-7, "1.2345e-7")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(-2.2250738585072014e-308, "-2.2250738585072014e-308")]
    [InlineData(1.7976931348623157e308, "1.7976931348623157e+308")]
    [InlineData(2.9802322387695312e-8, "2.9802322387695312e-8")]
    [InlineData(4.1045368012983762e-289, "4.1045368012983762e-289")]
    [InlineData(0.00001, "0.00001")]
    [InlineData(0.000015, "0.000015")]
    [InlineData(9.5e-7, "9.5e-7")]
    [InlineData(1e15, "1000000000000000")]
    [InlineData(1.5e16, "15000000000000000")]
    [InlineData(999999999999999900000.0, "999999999999999900000")]
    [InlineData(1.5e-10, "1.5e-10")]
    [InlineData(1e100, "1e+100")]
    public void ToStringDecimal(double value, string expected)
    {
        using var realm = new TestRealm();
        Assert.Equal(expected, NumberFormatting.ToString(value));
        Assert.Equal(expected, NumberFormatting.ToJsString(value).ToString());
        Span<char> buffer = stackalloc char[NumberFormatting.MaxLength];
        Assert.Equal(expected, buffer[..NumberFormatting.Format(value, buffer)].ToString());

        realm.Realm.GlobalObject.SetProperty("x", value);
        Assert.Equal(expected, realm.Call("String", value).AsString());
        Assert.Equal("a" + expected, realm.Realm.Execute("'a' + x").AsString());
        Assert.Equal(expected + "a", realm.Realm.Execute("x + 'a'").AsString());
        Assert.Equal("(" + expected + ")", realm.Realm.Execute("`(${x})`").AsString());
        Assert.Equal(new string('a', 40) + expected, realm.Realm.Execute("'a'.repeat(40) + x").AsString());
    }

    // The numbers and the precisions around the limits of the computation in 128 bits, and the numbers rounded to a power
    // of ten. The expected texts are toExponential(0, 2, 18, 19), then toPrecision(1, 3, 19, 20)
    [Theory]
    [InlineData(1e-20, "1e-20 1.00e-20 9.999999999999999452e-21 9.9999999999999994515e-21 1e-20 1.00e-20 9.999999999999999452e-21 9.9999999999999994515e-21")]
    [InlineData(1.0000000000000001e-20, "1e-20 1.00e-20 1.000000000000000096e-20 1.0000000000000000956e-20 1e-20 1.00e-20 1.000000000000000096e-20 1.0000000000000000956e-20")]
    [InlineData(1e-19, "1e-19 1.00e-19 9.999999999999999752e-20 9.9999999999999997525e-20 1e-19 1.00e-19 9.999999999999999752e-20 9.9999999999999997525e-20")]
    [InlineData(1e38, "1e+38 1.00e+38 9.999999999999999775e+37 9.9999999999999997749e+37 1e+38 1.00e+38 9.999999999999999775e+37 9.9999999999999997749e+37")]
    [InlineData(1.0000000000000001e38, "1e+38 1.00e+38 1.000000000000000166e+38 1.0000000000000001664e+38 1e+38 1.00e+38 1.000000000000000166e+38 1.0000000000000001664e+38")]
    [InlineData(1e23, "1e+23 1.00e+23 9.999999999999999161e+22 9.9999999999999991611e+22 1e+23 1.00e+23 9.999999999999999161e+22 9.9999999999999991611e+22")]
    [InlineData(9.995, "1e+1 9.99e+0 9.994999999999999218e+0 9.9949999999999992184e+0 1e+1 9.99 9.994999999999999218 9.9949999999999992184")]
    [InlineData(99.95, "1e+2 1.00e+2 9.995000000000000284e+1 9.9950000000000002842e+1 1e+2 100 99.95000000000000284 99.950000000000002842")]
    [InlineData(0.00099995, "1e-3 1.00e-3 9.999500000000001009e-4 9.9995000000000010092e-4 0.001 0.00100 0.0009999500000000001009 0.00099995000000000010092")]
    [InlineData(1e-7, "1e-7 1.00e-7 9.999999999999999547e-8 9.9999999999999995475e-8 1e-7 1.00e-7 9.999999999999999547e-8 9.9999999999999995475e-8")]
    [InlineData(123456789012345680000.0, "1e+20 1.23e+20 1.234567890123456840e+20 1.2345678901234568397e+20 1e+20 1.23e+20 1.234567890123456840e+20 1.2345678901234568397e+20")]
    [InlineData(1.7976931348623157e308, "2e+308 1.80e+308 1.797693134862315708e+308 1.7976931348623157081e+308 2e+308 1.80e+308 1.797693134862315708e+308 1.7976931348623157081e+308")]
    [InlineData(4503599627370497.5, "5e+15 4.50e+15 4.503599627370498000e+15 4.5035996273704980000e+15 5e+15 4.50e+15 4503599627370498.000 4503599627370498.0000")]
    [InlineData(2.5, "3e+0 2.50e+0 2.500000000000000000e+0 2.5000000000000000000e+0 3 2.50 2.500000000000000000 2.5000000000000000000")]
    public void FixedPrecisionLimits(double value, string expected)
    {
        using var realm = new TestRealm();
        realm.Realm.GlobalObject.SetProperty("x", value);
        Assert.Equal(expected, realm.Realm.Execute("[0, 2, 18, 19].map(d => x.toExponential(d)).concat([1, 3, 19, 20].map(d => x.toPrecision(d))).join(' ')").AsString());
        Assert.Equal("-" + expected.Replace(" ", " -", StringComparison.Ordinal), realm.Realm.Execute("[0, 2, 18, 19].map(d => (-x).toExponential(d)).concat([1, 3, 19, 20].map(d => (-x).toPrecision(d))).join(' ')").AsString());
    }

    [Theory]
    [InlineData(0.49999999999999994, "0")]
    [InlineData(0.5, "1")]
    [InlineData(1.5, "2")]
    [InlineData(2.5, "3")]
    [InlineData(-0.5, "-1")]
    [InlineData(-0.4, "-0")]
    [InlineData(1023.5, "1024")]
    [InlineData(4503599627370495.5, "4503599627370496")]
    [InlineData(9007199254740991.0, "9007199254740991")]
    [InlineData(9007199254740992.0, "9007199254740992")]
    [InlineData(1e20, "100000000000000000000")]
    [InlineData(1e21, "1e+21")]
    public void ToFixedWithoutDigits(double value, string expected)
    {
        using var realm = new TestRealm();
        Assert.Equal(expected, realm.CallWithThis(value, "Number.prototype.toFixed", 0).AsString());
    }

    // Number, the literals and parseInt read the same digits: around 2^53 / radix and 2^53, where the values stop to be
    // exact, and the numbers halfway between two doubles, with a digit far after that decides
    [Theory]
    [InlineData("0b", 2)]
    [InlineData("0o", 8)]
    [InlineData("0x", 16)]
    public void NonDecimalRounding(string prefix, int radix)
    {
        using var realm = new TestRealm();
        foreach (var value in GlobalFunctionsTests.GetRoundingIntegers(radix))
        {
            var text = GlobalFunctionsTests.FormatInteger(value, radix);
            var expected = double.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            Assert.Equal(expected, realm.Call("Number", prefix + text).AsNumber(), text);
            Assert.Equal(expected, realm.Realm.Execute(prefix + text).AsNumber(), text);
        }
    }

    [Fact]
    public void LongNonDecimalStrings()
    {
        using var realm = new TestRealm();
        Assert.Equal(Math.ScaleB(1, 800), realm.Call("Number", "0x" + new string('f', 200)).AsNumber());
        Assert.Equal(Math.ScaleB(1, 800), realm.Realm.Execute("0x" + new string('f', 200)).AsNumber());
        Assert.Equal(Math.ScaleB(1, 54), realm.Realm.Execute("0b1" + new string('0', 53) + "1").AsNumber());
        Assert.Equal(Math.ScaleB(1, 54), realm.Call("Number", "0b1" + new string('0', 53) + "1").AsNumber());
        Assert.Equal(Math.ScaleB(1, 53) + 4, realm.Call("Number", "0b1" + new string('0', 51) + "11").AsNumber());
        Assert.Equal(double.PositiveInfinity, realm.Call("Number", "0o" + new string('7', 400000)).AsNumber());
        Assert.True(double.IsNaN(realm.Call("Number", "0x" + new string('f', 100000) + "g").AsNumber()));
    }

    [Fact]
    public void ToStringSmallIntegersAreCached()
    {
        Assert.Same(NumberFormatting.ToJsString(5), NumberFormatting.ToJsString(5));
        Assert.Same(NumberFormatting.ToJsString(0), NumberFormatting.ToJsString(-0.0));

        // xunit cannot pass -0 to a theory: it is equal to 0
        using var realm = new TestRealm();
        Assert.Equal("0", NumberFormatting.ToString(-0.0));
        Assert.Equal("0,0,a0,0a,0", realm.Realm.Execute("[String(-0), -0 + '', 'a' + -0, -0 + 'a', `${-0}`].join()").AsString());
        Assert.Equal("1023", NumberFormatting.ToJsString(1023).ToString());
    }

    [Fact]
    public void ToStringRadix2Subnormal()
    {
        using var realm = new TestRealm();
        Assert.Equal("0." + new string('0', 1073) + "1", realm.CallWithThis(5e-324, "Number.prototype.toString", 2).AsString());
    }

    [Fact]
    public void ArgumentRanges()
    {
        using var realm = new TestRealm();
        Assert.Equal("RangeError", realm.GetErrorName(() => realm.CallWithThis(1, "Number.prototype.toFixed", 101)));
        Assert.Equal("RangeError", realm.GetErrorName(() => realm.CallWithThis(1, "Number.prototype.toFixed", double.PositiveInfinity)));
        Assert.Equal("RangeError", realm.GetErrorName(() => realm.CallWithThis(double.NaN, "Number.prototype.toFixed", -1)));
        Assert.Equal("RangeError", realm.GetErrorName(() => realm.CallWithThis(1, "Number.prototype.toExponential", -1)));
        Assert.Equal("RangeError", realm.GetErrorName(() => realm.CallWithThis(1, "Number.prototype.toPrecision", 0)));
        Assert.Equal("RangeError", realm.GetErrorName(() => realm.CallWithThis(1, "Number.prototype.toString", 1)));
        Assert.Equal("RangeError", realm.GetErrorName(() => realm.CallWithThis(1, "Number.prototype.toString", 37)));

        // A non-finite number is formatted before the range of the argument is checked
        Assert.Equal("Infinity", realm.CallWithThis(double.PositiveInfinity, "Number.prototype.toExponential", 1000).AsString());
        Assert.Equal("NaN", realm.CallWithThis(double.NaN, "Number.prototype.toPrecision", 1000).AsString());
        Assert.Equal("1.000", realm.CallWithThis(1, "Number.prototype.toFixed", 3.9).AsString());
    }

    [Fact]
    public void ThisValue()
    {
        using var realm = new TestRealm();
        var wrapper = realm.Construct("Number", 42);
        Assert.Equal(42, realm.CallWithThis(wrapper, "Number.prototype.valueOf").AsNumber());
        Assert.Equal("101010", realm.CallWithThis(wrapper, "Number.prototype.toString", 2).AsString());
        Assert.Equal("TypeError", realm.GetErrorName(() => realm.CallWithThis("1", "Number.prototype.valueOf")));
        Assert.Equal("TypeError", realm.GetErrorName(() => realm.CallWithThis(realm.CreateObject(), "Number.prototype.toFixed")));
        Assert.Equal(0, realm.CallWithThis(realm.Get("Number.prototype"), "Number.prototype.valueOf").AsNumber());
    }

    [Fact]
    public void Constructor()
    {
        using var realm = new TestRealm();
        Assert.Equal(0, realm.Call("Number").AsNumber());
        Assert.True(double.IsNaN(realm.Call("Number", JsValue.Undefined).AsNumber()));
        Assert.Equal(255, realm.Call("Number", " 0xff ").AsNumber());
        Assert.Equal(18446744073709551616.0, realm.Call("Number", JsValue.FromBigInt(BigInteger.Pow(2, 64) - 1)).AsNumber());
        Assert.Equal(9007199254740992.0, realm.Call("Number", JsValue.FromBigInt(BigInteger.Pow(2, 53) + 1)).AsNumber());
        Assert.Equal(9007199254740996.0, realm.Call("Number", JsValue.FromBigInt(BigInteger.Pow(2, 53) + 3)).AsNumber());
        Assert.Equal(double.MaxValue, realm.Call("Number", JsValue.FromBigInt(BigInteger.Pow(2, 1024) - BigInteger.Pow(2, 970) - 1)).AsNumber());
        Assert.Equal(double.PositiveInfinity, realm.Call("Number", JsValue.FromBigInt(BigInteger.Pow(2, 1024) - BigInteger.Pow(2, 970))).AsNumber());
        Assert.Equal(double.NegativeInfinity, realm.Call("Number", JsValue.FromBigInt(-BigInteger.Pow(2, 1100))).AsNumber());

        var wrapper = realm.Construct("Number", "12").AsObject();
        Assert.Equal(ObjectClass.Number, wrapper.Class);
        Assert.Same(realm.Get("Number.prototype").AsObject(), wrapper.GetPrototypeOf());
    }

    [Fact]
    public void Statics()
    {
        using var realm = new TestRealm();
        Assert.Equal(realm.Get("parseInt"), realm.Get("Number.parseInt"));
        Assert.Equal(realm.Get("parseFloat"), realm.Get("Number.parseFloat"));
        Assert.Equal(Math.Pow(2, -52), realm.Get("Number.EPSILON").AsNumber());
        Assert.Equal(5e-324, realm.Get("Number.MIN_VALUE").AsNumber());
        Assert.Equal(9007199254740991, realm.Get("Number.MAX_SAFE_INTEGER").AsNumber());

        Assert.True(realm.Call("Number.isInteger", 5.0).AsBoolean());
        Assert.False(realm.Call("Number.isInteger", 5.5).AsBoolean());
        Assert.False(realm.Call("Number.isInteger", "5").AsBoolean());
        Assert.False(realm.Call("Number.isInteger", double.PositiveInfinity).AsBoolean());
        Assert.True(realm.Call("Number.isSafeInteger", 9007199254740991.0).AsBoolean());
        Assert.False(realm.Call("Number.isSafeInteger", 9007199254740992.0).AsBoolean());
        Assert.False(realm.Call("Number.isNaN", "NaN").AsBoolean());
        Assert.True(realm.Call("Number.isNaN", double.NaN).AsBoolean());
        Assert.False(realm.Call("Number.isFinite", "1").AsBoolean());

        var constructor = realm.Get("Number").AsObject();
        Assert.True(constructor.GetOwnProperty(new PropertyKey("MAX_VALUE"), out var descriptor));
        Assert.Equal(PropertyFlags.None, descriptor.Flags);
        Assert.Equal(1, constructor.Get(new PropertyKey("length")).AsNumber());
    }

    // parse-number-fxx-test-data (https://github.com/nigeltao/parse-number-fxx-test-data): decimal strings with the bits of
    // the closest float64. Corpus/ParseNumberFxx.md says how the sample is made, and how to fetch and run the whole corpus.
    // The literals of more than 4,096 characters are shortened before the runtime parses them
    [Fact]
    public void LongDecimalLiterals()
    {
        var zeros = new string('0', 5000);
        var digits = string.Concat(Enumerable.Repeat("1234567890", 500));

        // Halfway between 1 and the next number: only the last digit tells how to round
        const string Halfway = "1.00000000000000011102230246251565404236316680908203125";
        string[] literals =
        [
            zeros, zeros + "." + zeros, "." + zeros + "1", "1" + zeros, zeros + "12.5" + zeros, digits, digits + "." + digits, "0." + digits, "." + zeros + digits,
            digits + "e-4990", "0." + zeros + "15e5001", "0." + zeros + "15E+" + zeros + "5001", "15" + zeros + "e-5000", "1" + zeros + "e-5400", "1e" + new string('9', 5000), "1e-" + new string('9', 5000), "0e" + new string('9', 5000),
            Halfway + zeros, Halfway + zeros + "1", "1.00000000000000033306690738754696212708950042724609375" + zeros, "4.9406564584124654e-324" + "", "2" + zeros + "e-5324", "3" + zeros + "e-5324", "17976931348623157" + zeros + "e-4708", "17976931348623159" + zeros + "e-4708",
        ];

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        foreach (var literal in literals)
        {
            var expected = BitConverter.DoubleToInt64Bits(double.Parse(literal, CultureInfo.InvariantCulture));
            var name = literal.Length + ": " + literal[..Math.Min(literal.Length, 20)];
            Assert.Equal(expected, BitConverter.DoubleToInt64Bits(NumberParsing.StringToNumber(literal)), name);
            Assert.Equal(expected | long.MinValue, BitConverter.DoubleToInt64Bits(NumberParsing.StringToNumber("-" + literal)), name);
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("literal", literal);
            }

            Assert.Equal(expected, BitConverter.DoubleToInt64Bits(realm.Evaluate("parseFloat(literal + 'x')").AsNumber()), name);
            if (literal[0] is not '0' || literal[1] is '.' or 'e')
            {
                Assert.Equal(expected, BitConverter.DoubleToInt64Bits(realm.Evaluate("(0, eval)(literal)").AsNumber()), name);
                if (literal[0] is not '.')
                {
                    Assert.Equal(expected, BitConverter.DoubleToInt64Bits(realm.Evaluate("JSON.parse(literal)").AsNumber()), name);
                }
            }
        }

        Assert.True(double.IsNaN(NumberParsing.StringToNumber(digits + "x")));
        Assert.True(double.IsNaN(NumberParsing.StringToNumber(digits + "e")));
        Assert.True(double.IsNaN(NumberParsing.StringToNumber(digits + ".1.")));
    }

    [Fact]
    public void ParseNumberFxx_Sample()
    {
        using var stream = typeof(NumberBuiltinsTests).Assembly.GetManifestResourceStream("Corpus.ParseNumberFxx.txt.gz") ?? throw new InvalidOperationException("Missing the ParseNumberFxx sample");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        Assert.HasCountGreaterThan(10000, lines);
        var failures = VerifyParseNumberFxx(lines);
        Assert.Equal("", failures);
    }

    [Fact]
    public void ParseNumberFxx_FullCorpus()
    {
        var directory = FindParseNumberFxxCorpus();
        if (directory is null)
        {
            global::Xunit.Assert.Skip("parse-number-fxx-test-data is not fetched. Run 'dotnet run eng/javascriptengine/fetch-tests.cs parse-number-fxx-test-data'.");
        }

        var files = Directory.GetFiles(directory, "*.txt");
        Assert.NotEmpty(files);
        var failures = new StringBuilder();
        Parallel.ForEach(files.SelectMany(file => File.ReadLines(file).Chunk(50_000)), chunk =>
        {
            var result = VerifyParseNumberFxx(chunk);
            if (result.Length > 0)
            {
                lock (failures)
                {
                    failures.Append(result);
                }
            }
        });

        Assert.Equal("", failures.ToString());
    }

    private static string? FindParseNumberFxxCorpus()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Path.Exists(Path.Combine(directory.FullName, ".git")))
            {
                var path = Path.Combine(directory.FullName, "tests", "Meziantou.Framework.JavaScriptEngine.External", "parse-number-fxx-test-data", "data");
                return Directory.Exists(path) ? path : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Checks the lines of the corpus ("f16 f32 f64 string", the bits in hexadecimal): StringToNumber, parseFloat, the numeric
    /// literals and JSON.parse give the bits of f64 (the strings are adapted to the grammar of each), and Number::toString
    /// gives a string that StringToNumber parses to the same bits. Returns the failures, at most 20.
    /// </summary>
    private static string VerifyParseNumberFxx(IReadOnlyList<string> lines)
    {
        var failures = new StringBuilder();
        var failureCount = 0;
        void Fail(string line, string check, double actual)
        {
            if (++failureCount <= 20)
            {
                failures.Append(CultureInfo.InvariantCulture, $"{line}: {check} gives {BitConverter.DoubleToUInt64Bits(actual):X16}\n");
            }
        }

        using var realm = new TestRealm();
        var literals = new StringBuilder();
        var literalLines = new List<(string Line, ulong Bits)>();
        foreach (var line in lines)
        {
            var parts = line.Split(' ');
            var bits = ulong.Parse(parts[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            var text = parts[3];
            var expected = BitConverter.UInt64BitsToDouble(bits);

            var actual = NumberParsing.StringToNumber(text);
            if (BitConverter.DoubleToUInt64Bits(actual) != bits)
            {
                Fail(line, "StringToNumber", actual);
            }

            actual = NumberParsing.StringToNumber("-" + text);
            if (BitConverter.DoubleToUInt64Bits(actual) != (bits | 0x8000_0000_0000_0000))
            {
                Fail(line, "StringToNumber(-)", actual);
            }

            actual = GlobalFunctionsBuiltins.ParseFloat(text + "x");
            if (BitConverter.DoubleToUInt64Bits(actual) != bits)
            {
                Fail(line, "parseFloat", actual);
            }

            // The numeric literals and JSON have no leading zeros; JSON also needs digits before and after the point
            var trimmed = text.AsSpan();
            while (trimmed.Length > 1 && trimmed[0] == '0' && char.IsAsciiDigit(trimmed[1]))
            {
                trimmed = trimmed[1..];
            }

            literals.Append(trimmed).Append('\n');
            literalLines.Add((line, bits));

            var json = trimmed.ToString();
            if (json[0] == '.')
            {
                json = "0" + json;
            }

            var point = json.IndexOf('.', StringComparison.Ordinal);
            if (point >= 0 && (point + 1 == json.Length || !char.IsAsciiDigit(json[point + 1])))
            {
                json = json.Insert(point + 1, "0");
            }

            var jsonValue = JsonParser.Parse(realm.Realm, json, trackSource: false, out _);
            actual = jsonValue.AsNumber();
            if (BitConverter.DoubleToUInt64Bits(actual) != bits)
            {
                Fail(line, "JSON.parse", actual);
            }

            var formatted = NumberFormatting.ToString(expected);
            actual = NumberParsing.StringToNumber(formatted);
            if (BitConverter.DoubleToUInt64Bits(actual) != bits)
            {
                Fail(line, "StringToNumber(Number::toString) of " + formatted, actual);
            }
        }

        var lexer = new Lexer(new SourceText(literals.ToString()), isModule: false, allowHashbang: false);
        foreach (var (line, bits) in literalLines)
        {
            var token = lexer.NextToken();
            if (token.Kind is not TokenKind.NumericLiteral || BitConverter.DoubleToUInt64Bits(token.Number) != bits)
            {
                Fail(line, "the numeric literal (" + token.Kind + ")", token.Number);
            }
        }

        if (failureCount > 20)
        {
            failures.Append(CultureInfo.InvariantCulture, $"... and {failureCount - 20} other failures\n");
        }

        return failures.ToString();
    }
}
