using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.Framework.Toml.Tests;

public sealed class Utf8TomlReaderTests
{
    [Theory]
    [MemberData(nameof(StandardTests.ListTomlFiles), "valid", MemberType = typeof(StandardTests))]
    public void ReadsTheValidTomlTestCases(string name)
    {
        var testCase = StandardTests.GetCase(name);
        var tokens = ReadAll(testCase.Bytes, new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Allow });
        Assert.Equal(tokens.Count, ReadAll(testCase.Bytes, default).Count + tokens.Count(token => token.Type == Utf8TomlTokenType.Comment));
    }

    [Theory]
    [MemberData(nameof(StandardTests.ListTomlFiles), "valid", MemberType = typeof(StandardTests))]
    public void ReadingInBlocks_ReturnsTheSameTokens(string name)
    {
        var testCase = StandardTests.GetCase(name);
        var options = new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Allow };
        var expected = ReadAll(testCase.Bytes, options);
        foreach (var blockSize in new[] { 1, 2, 3, 7 })
        {
            Assert.Equal(expected, ReadInBlocks(testCase.Bytes, options, blockSize));
        }
    }

    [Fact]
    public void Read_KeyValue()
    {
        var tokens = ReadAll("a.\"b\" . 'c' = 1\n[x.y]\n[[z]]\nv = [1, 'a', {k = true}]\n"u8.ToArray(), default);
        Assert.Equal(
            [
                (Utf8TomlTokenType.PropertyName, "a"),
                (Utf8TomlTokenType.PropertyName, "b"),
                (Utf8TomlTokenType.PropertyName, "c"),
                (Utf8TomlTokenType.Integer, "1"),
                (Utf8TomlTokenType.TableHeader, "["),
                (Utf8TomlTokenType.PropertyName, "x"),
                (Utf8TomlTokenType.PropertyName, "y"),
                (Utf8TomlTokenType.ArrayOfTablesHeader, "[["),
                (Utf8TomlTokenType.PropertyName, "z"),
                (Utf8TomlTokenType.PropertyName, "v"),
                (Utf8TomlTokenType.StartArray, "["),
                (Utf8TomlTokenType.Integer, "1"),
                (Utf8TomlTokenType.String, "a"),
                (Utf8TomlTokenType.StartInlineTable, "{"),
                (Utf8TomlTokenType.PropertyName, "k"),
                (Utf8TomlTokenType.Boolean, "true"),
                (Utf8TomlTokenType.EndInlineTable, "}"),
                (Utf8TomlTokenType.EndArray, "]"),
            ],
            tokens.Select(token => (token.Type, token.Value)));
        Assert.Equal([false, false, true], tokens.Take(3).Select(token => (token.Flags & Utf8TomlTokenFlags.LastKeySegment) != Utf8TomlTokenFlags.None));
    }

    // An ASCII value is compared with the text without transcoding it
    [Theory]
    [InlineData("a = 'abc'", "abc", true)]
    [InlineData("a = 'abc'", "abd", false)]
    [InlineData("a = 'abc'", "ab", false)]
    [InlineData("a = '\u00E9'", "\u00E9", true)]
    [InlineData("a = '\u00E9'", "ab", false)]
    [InlineData("a = '\u00E9a'", "\u00E9", false)]
    [InlineData("a = \"a\\u0062c\"", "abc", true)]
    [InlineData("a = 'ab'", "aé", false)]
    public void ValueTextEquals_ComparesTheText(string toml, string text, bool expected)
    {
        var reader = new Utf8TomlReader(Encoding.UTF8.GetBytes(toml));
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.Equal(expected, reader.ValueTextEquals(text));
        Assert.Equal(expected, reader.ValueTextEquals(text.AsSpan()));
    }

    [Theory]
    [InlineData("a = \"a\\tb\\u00E9\\U0001F600\\x41\\e\"", "a\tb\u00E9\U0001F600A\u001B")]
    [InlineData("a = \"\"\"\nline1\\\n   line2\"\"\"", "line1line2")]
    [InlineData("a = '''\r\nx''y'''''", "x''y''")]
    [InlineData("a = \"\"", "")]
    public void GetString_DecodesTheValue(string toml, string expected)
    {
        var reader = new Utf8TomlReader(Encoding.UTF8.GetBytes(toml));
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.Equal(Utf8TomlTokenType.String, reader.TokenType);
        Assert.Equal(expected, reader.GetString());
        Assert.True(reader.ValueTextEquals(expected));
        Assert.True(reader.ValueTextEquals(Encoding.UTF8.GetBytes(expected)));
        Assert.False(reader.ValueTextEquals(expected + "x"));

        var chars = new char[reader.ValueSpan.Length];
        Assert.Equal(expected, chars.AsSpan(0, reader.CopyString(chars)).ToString());
        var bytes = new byte[reader.ValueSpan.Length];
        Assert.Equal(expected, Encoding.UTF8.GetString(bytes, 0, reader.CopyString(bytes)));
    }

    [Theory]
    [InlineData("a = 1_000", 1000L)]
    [InlineData("a = -0x10", null)]
    [InlineData("a = 0xDEAD_beef", 0xDEADBEEFL)]
    [InlineData("a = 0o777", 511L)]
    [InlineData("a = 0b1010", 10L)]
    [InlineData("a = -9223372036854775808", long.MinValue)]
    [InlineData("a = 9223372036854775807", long.MaxValue)]
    [InlineData("a = 9223372036854775808", null)]
    [InlineData("a = 0", 0L)]
    [InlineData("a = -0", 0L)]
    [InlineData("a = +12", 12L)]
    [InlineData("a = 123456789012345", 123456789012345L)]
    [InlineData("a = -1234567890123456", -1234567890123456L)]
    [InlineData("a = 01", null)]
    [InlineData("a = -01", null)]
    [InlineData("a = +", null)]
    [InlineData("a = 1x", null)]
    [InlineData("a = 1__0", null)]
    [InlineData("a = 0X1", null)]
    public void Integers(string toml, long? expected)
    {
        // The value ends with the document, or before another token
        foreach (var suffix in new[] { "", "\n", " ", "\t# c", "\r\n" })
        {
            var bytes = Encoding.UTF8.GetBytes(toml + suffix);
            if (expected is null)
            {
                Assert.Throws<TomlException>(() => ReadAll(bytes, default));
                continue;
            }

            var reader = new Utf8TomlReader(bytes);
            reader.Read();
            reader.Read();
            Assert.Equal(Utf8TomlTokenType.Integer, reader.TokenType);
            Assert.Equal(expected.Value, reader.GetInt64());
        }
    }

    [Theory]
    [InlineData("a = 1.5", 1.5)]
    [InlineData("a = -1e-3", -1e-3)]
    [InlineData("a = 6.626e-3_4", 6.626e-34)]
    [InlineData("a = inf", double.PositiveInfinity)]
    [InlineData("a = -inf", double.NegativeInfinity)]
    [InlineData("a = 1.", null)]
    [InlineData("a = 01.5", null)]
    [InlineData("a = 1.5.5", null)]
    [InlineData("a = 1._5", null)]
    [InlineData("a = .1", null)]
    [InlineData("a = 1e400", null)]
    public void Floats(string toml, double? expected)
    {
        // The value ends with the document, or before another token
        foreach (var suffix in new[] { "", "\n", " ", "\t# c", "\r\n" })
        {
            var bytes = Encoding.UTF8.GetBytes(toml + suffix);
            if (expected is null)
            {
                Assert.Throws<TomlException>(() => ReadAll(bytes, default));
                continue;
            }

            var reader = new Utf8TomlReader(bytes);
            reader.Read();
            reader.Read();
            Assert.Equal(Utf8TomlTokenType.Float, reader.TokenType);
            Assert.Equal(expected.Value, reader.GetDouble());
        }
    }

    // The reader parses decimals of up to 15 digits itself: the values must be the ones of double.Parse, including -0.0
    [Theory]
    [InlineData("0.0")]
    [InlineData("-0.0")]
    [InlineData("+0.5")]
    [InlineData("0.1")]
    [InlineData("0.3")]
    [InlineData("123456789012345.0")]
    [InlineData("1234567890123456.0")]
    [InlineData("0.000000000000001")]
    [InlineData("9007199254740993.0")]
    [InlineData("1.7976931348623157")]
    [InlineData("6.626e-34")]
    [InlineData("5e+22")]
    [InlineData("1e22")]
    [InlineData("1e23")]
    [InlineData("-1E-22")]
    [InlineData("1e-23")]
    [InlineData("0e0")]
    [InlineData("-0e99")]
    [InlineData("1.5e00022")]
    [InlineData("123456789012345e22")]
    [InlineData("9007199254740993e0")]
    [InlineData("1.234567e+16")]
    [InlineData("4.9e-324")]
    [InlineData("1.7976931348623157e308")]
    [InlineData("1e-99999999999")]
    public void Floats_AreTheValuesOfDoubleParse(string text)
    {
        AssertFloat(text);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Floats_RandomDecimals_AreTheValuesOfDoubleParse()
    {
        var random = new Random(42);
        var builder = new StringBuilder();
        for (var i = 0; i < 20_000; i++)
        {
            builder.Clear();
            if (random.Next(3) == 0)
            {
                builder.Append(random.Next(2) == 0 ? '-' : '+');
            }

            // 1 to 18 digits, around the 15 digits the reader parses itself
            var digitCount = random.Next(1, 19);
            var integerDigits = random.Next(1, digitCount + 1);
            builder.Append(integerDigits == 1 ? (char)('0' + random.Next(10)) : (char)('1' + random.Next(9)));
            for (var j = 1; j < integerDigits; j++)
            {
                builder.Append((char)('0' + random.Next(10)));
            }

            builder.Append('.');
            for (var j = integerDigits; j < Math.Max(digitCount, integerDigits + 1); j++)
            {
                builder.Append((char)('0' + random.Next(10)));
            }

            AssertFloat(builder.ToString());

            // The exponents around the largest power of ten that is exact
            builder.Append(random.Next(2) == 0 ? 'e' : 'E').Append(random.Next(3) switch { 0 => "", 1 => "+", _ => "-" }).Append(random.Next(45));
            AssertFloat(builder.ToString());
        }
    }

    private static void AssertFloat(string text)
    {
        var expected = double.Parse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var suffix in new[] { "", "\n" })
        {
            var reader = new Utf8TomlReader(Encoding.UTF8.GetBytes("a = " + text + suffix));
            reader.Read();
            reader.Read();
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(reader.GetDouble()));
        }
    }

    // The elements of an array and the keys of an inline table are read the same way whatever separates them
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t ")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData(" # c\n")]
    [InlineData("\n  # c ],}\r\n\n ")]
    public void ArraysAndInlineTables_Separators(string gap)
    {
        var toml = "a = [1,[],{},{b=2,c=[\"x\",'y',],},1979-05-27,-inf,]\n";
        var expected = ReadValues(toml);
        var separated = "a = " + string.Concat(toml[4..^1].Select(c => c switch
        {
            '[' or '{' => c + gap,
            ',' => gap + c + gap,
            ']' or '}' => gap + c,
            '=' => " = ",
            _ => c.ToString(),
        })) + "\n";
        Assert.Equal(expected, ReadValues(separated));

        // Every truncation is an error, except the one without the last line break
        for (var length = 1; length < separated.Length - 1; length++)
        {
            Assert.Throws<TomlException>(() => ReadValues(separated[..length]));
        }

        static List<string> ReadValues(string text)
        {
            var result = new List<string>();
            var reader = new Utf8TomlReader(Encoding.UTF8.GetBytes(text), new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Skip });
            while (reader.Read())
            {
                result.Add(FormattableString.Invariant($"{reader.TokenType} {reader.CurrentDepth} {Encoding.UTF8.GetString(reader.ValueSpan)}"));
            }

            return result;
        }
    }

    [Theory]
    [InlineData("a = 1979-05-27T07:32:00Z", Utf8TomlTokenType.OffsetDateTime, "1979-05-27T07:32:00Z")]
    [InlineData("a = 1979-05-27 07:32:00.999999-07:00", Utf8TomlTokenType.OffsetDateTime, "1979-05-27T07:32:00.999999-07:00")]
    [InlineData("a = 1979-05-27T07:32", Utf8TomlTokenType.LocalDateTime, "1979-05-27T07:32:00")]
    [InlineData("a = 1979-05-27", Utf8TomlTokenType.LocalDate, "1979-05-27")]
    [InlineData("a = 07:32:00.123456789", Utf8TomlTokenType.LocalTime, "07:32:00.1234567")]
    public void Dates(string toml, Utf8TomlTokenType type, string expected)
    {
        var reader = new Utf8TomlReader(Encoding.UTF8.GetBytes(toml));
        reader.Read();
        reader.Read();
        Assert.Equal(type, reader.TokenType);
        Assert.Equal(expected, reader.GetTomlDateTime().ToString());
    }

    // The end of a block can be anywhere in a value, such as between a date and its time
    [Theory]
    [InlineData("1979-05-27T07:32:00Z")]
    [InlineData("1979-05-27 07:32:00.999999-07:00")]
    [InlineData("1979-05-27 07:32:00")]
    [InlineData("1979-05-27 07:32")]
    [InlineData("1979-05-27 ")]
    [InlineData("1979-05-27")]
    [InlineData("07:32:00.123456789")]
    public void Dates_SplitInTwoBlocks(string text)
    {
        foreach (var toml in new[] { $"a = {text}\nb = 1\n", $"a = [{text}, {text}]\n", $"a = {text}" })
        {
            var utf8 = Encoding.UTF8.GetBytes(toml);
            var expected = ReadInBlocks(utf8, options: default, blockSize: utf8.Length);
            for (var split = 1; split < utf8.Length; split++)
            {
                var actual = new List<TokenInfo>();
                var first = new Utf8TomlReader(utf8.AsSpan(0, split), isFinalBlock: false, new Utf8TomlReaderState(default));
                while (first.Read())
                {
                    actual.Add(CreateToken(ref first));
                }

                var second = new Utf8TomlReader(utf8.AsSpan((int)first.BytesConsumed), isFinalBlock: true, first.CurrentState);
                while (second.Read())
                {
                    actual.Add(CreateToken(ref second));
                }

                Assert.Equal(expected, actual);
            }
        }
    }

    [Theory]
    [InlineData("a = [true,false]", "true", "false")]
    [InlineData("a = [1,-2.5]", "1", "-2.5")]
    [InlineData("a = {b=1,c=true}", "1", "true")]
    [InlineData("a = {b=0.5}#c", "0.5")]
    public void Values_WithoutSpaces(string toml, params string[] expected)
    {
        var tokens = ReadAll(Encoding.UTF8.GetBytes(toml), default);
        Assert.Equal(expected, tokens.Where(token => token.Type is Utf8TomlTokenType.Integer or Utf8TomlTokenType.Float or Utf8TomlTokenType.Boolean).Select(token => token.Value));
    }

    [Theory]
    [InlineData("a = truex\n")]
    [InlineData("a = tru\n")]
    [InlineData("a = false.\n")]
    [InlineData("a = [true false]\n")]
    [InlineData("a = 1\nb = 2 x")]
    [InlineData("a = ")]
    [InlineData("a\n= 1")]
    [InlineData("[a")]
    [InlineData("[[a]")]
    [InlineData("a = [1 2]")]
    [InlineData("a = {b = 1 c = 2}")]
    [InlineData("a = \"\\q\"")]
    [InlineData("a = \"\\uD800\"")]
    [InlineData("a = 'x\ny'")]
    [InlineData("a = 1 # \u0001")]
    [InlineData("a = \"\"\"\"\"\"\"\"\"")]
    [InlineData("a = 1\r")]
    public void InvalidSyntax_Throws(string toml)
    {
        Assert.Throws<TomlException>(() => ReadAll(Encoding.UTF8.GetBytes(toml), default));
    }

    [Fact]
    public void InvalidUtf8_Throws()
    {
        Assert.Throws<TomlException>(() => ReadAll([(byte)'a', (byte)'=', (byte)'"', 0xFF, (byte)'"'], default));
    }

    [Fact]
    public void Error_ReportsTheLineAndColumn()
    {
        var exception = Assert.Throws<TomlException>(() => ReadAll("a = 1\n\u00E9b = 'x' y"u8.ToArray(), default));
        Assert.Equal(2, exception.Line);
        Assert.Equal(1, exception.Column);

        exception = Assert.Throws<TomlException>(() => ReadAll("a = 1\nb = '\u00E9' y"u8.ToArray(), default));
        Assert.Equal(2, exception.Line);
        Assert.Equal(9, exception.Column);
    }

    [Fact]
    public void MaxDepth_Throws()
    {
        var options = new Utf8TomlReaderOptions { MaxDepth = 2 };
        ReadAll("a = [1]"u8.ToArray(), options);
        var exception = Assert.Throws<TomlException>(() => ReadAll("a = [[1]]"u8.ToArray(), options));
        Assert.Contains("maximum depth of 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Skip_SkipsTheValue()
    {
        var reader = new Utf8TomlReader("a.b = [1, {c = [2]}]\nd = 3"u8);
        Assert.True(reader.Read());
        reader.Skip();
        Assert.True(reader.Read());
        Assert.True(reader.ValueTextEquals("d"u8));
    }

    [Fact]
    public void ByteOrderMark_IsSkipped()
    {
        var tokens = ReadAll([0xEF, 0xBB, 0xBF, (byte)'a', (byte)'=', (byte)'1'], default);
        Assert.HasCount(2, tokens);
    }

    internal sealed record TokenInfo(Utf8TomlTokenType Type, Utf8TomlTokenFlags Flags, long Start, string Value);

    private static TokenInfo CreateToken(ref Utf8TomlReader reader)
    {
        var value = reader.TokenType is Utf8TomlTokenType.String or Utf8TomlTokenType.PropertyName or Utf8TomlTokenType.Comment
            ? reader.GetString()
            : Encoding.UTF8.GetString(reader.ValueSpan);
        return new TokenInfo(reader.TokenType, reader.TokenFlags, reader.BufferOffset + reader.TokenStartIndex, value);
    }

    internal static List<TokenInfo> ReadAll(byte[] utf8, Utf8TomlReaderOptions options)
    {
        var result = new List<TokenInfo>();
        var reader = new Utf8TomlReader(utf8, options);
        while (reader.Read())
        {
            result.Add(CreateToken(ref reader));
        }

        return result;
    }

    // The kinds of the containers past the 64th are in an array, which the copies of the reader share
    [Theory]
    [InlineData(5)]
    [InlineData(33)]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(66)]
    [InlineData(130)]
    [InlineData(200)]
    public void Read_CopyOfTheReader_DoesNotChangeTheOriginal(int depth)
    {
        var options = new Utf8TomlReaderOptions { MaxDepth = 1000 };
        var toml = Encoding.UTF8.GetBytes("a = " + new string('[', depth) + "1, 2], {x = {y = [3]}}" + new string(']', depth - 1) + "\nb = 1");
        var expected = ReadAll(toml, options);

        var tokenCount = 0;
        var reader = new Utf8TomlReader(toml, options);
        do
        {
            // The copy reads up to the end, then the original and a reader created from its state read the same tokens
            var copy = reader;
            var state = reader.CurrentState;
            var consumed = (int)reader.BytesConsumed;
            Assert.Equal(expected[tokenCount..], ReadToEnd(ref copy));

            var resumed = new Utf8TomlReader(toml.AsSpan(consumed), isFinalBlock: true, state);
            Assert.Equal(expected[tokenCount..], ReadToEnd(ref resumed));
            tokenCount++;
        }
        while (reader.Read());

        Assert.Equal(expected.Count + 1, tokenCount);

        static List<TokenInfo> ReadToEnd(ref Utf8TomlReader reader)
        {
            var result = new List<TokenInfo>();
            while (reader.Read())
            {
                result.Add(CreateToken(ref reader));
            }

            return result;
        }
    }

    internal static List<TokenInfo> ReadInBlocks(byte[] utf8, Utf8TomlReaderOptions options, int blockSize)
    {
        var result = new List<TokenInfo>();
        var state = new Utf8TomlReaderState(options);
        var start = 0;
        var end = Math.Min(blockSize, utf8.Length);
        while (true)
        {
            var isFinal = end == utf8.Length;
            var reader = new Utf8TomlReader(utf8.AsSpan(start, end - start), isFinal, state);
            while (reader.Read())
            {
                result.Add(CreateToken(ref reader));
            }

            if (isFinal)
            {
                return result;
            }

            start += (int)reader.BytesConsumed;
            state = reader.CurrentState;
            end = Math.Min(end + blockSize, utf8.Length);
        }
    }
}
