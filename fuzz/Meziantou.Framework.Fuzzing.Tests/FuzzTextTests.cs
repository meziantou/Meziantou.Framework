using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Fuzzing.Tests;

public sealed class FuzzTextTests
{
    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("caf\u00E9 \u4E2D \U0001F600")]
    public void EncodeThenDecodeRoundTrips(string text)
    {
        Assert.Equal(text, FuzzText.Decode(FuzzText.Encode(text)));
    }

    [Fact]
    public void AssertMessageIsOnlyFormattedWhenTheAssertionFails()
    {
        var value = new FormatCounter();
        FuzzAssert.True(condition: true, $"a {value}");
        FuzzAssert.False(condition: false, $"a {value}");
        Assert.Equal(0, value.Count);

        Assert.Equal("a 1 b", Assert.Throws<FuzzAssertionException>(() => FuzzAssert.True(condition: false, $"a {value} b")).Message);
        Assert.Equal("a 2,   x", Assert.Throws<FuzzAssertionException>(() => FuzzAssert.False(condition: true, $"a {value}, {"x",3}")).Message);
        Assert.Equal(2, value.Count);
    }

    [Fact]
    public void UnpairedSurrogatesRoundTrip()
    {
        // Built from char values: xunit sends InlineData through UTF-8, which loses unpaired surrogates
        var text = new string(['a', (char)0xD800, 'b', (char)0xDFFF, (char)0xDC00, (char)0xD83D]);
        Assert.Equal(text, FuzzText.Decode(FuzzText.Encode(text)));
    }

    [Fact]
    public void InvalidBytesDecodeToUnpairedLowSurrogates()
    {
        Assert.Equal(new string(['a', (char)0xDCFF, (char)0xDCC3, 'b']), FuzzText.Decode([(byte)'a', 0xFF, 0xC3, (byte)'b']));
    }

    [Fact]
    public void DictionaryEscapesNonPrintableBytes()
    {
        var target = new FuzzTarget("test", _ => { }) { Dictionary = ["a\"b", "\\", "\n\u00E9"] };
        Assert.Equal("\"a\\x22b\"\n\"\\x5C\"\n\"\\x0A\\xC3\\xA9\"\n", FuzzProgram.GetDictionary(target));
    }

    [Fact]
    public void BinaryDictionaryWritesOneBytePerCharacter()
    {
        var target = new FuzzTarget("test", _ => { }) { Dictionary = ["\u00FF\u00D8", "\u0089PNG", "\0a\u007F\u0080"], DictionaryEncoding = FuzzDictionaryEncoding.Binary };
        Assert.Equal([0xFF, 0xD8], target.GetTokenBytes("\u00FF\u00D8"));
        Assert.Equal("\"\\xFF\\xD8\"\n\"\\x89PNG\"\n\"\\x00a\\x7F\\x80\"\n", FuzzProgram.GetDictionary(target));
    }

    [Fact]
    public void BinaryDictionaryRejectsCharactersAboveOneByte()
    {
        var target = new FuzzTarget("test", _ => { }) { Dictionary = ["a\u0100"], DictionaryEncoding = FuzzDictionaryEncoding.Binary };
        Assert.Throws<ArgumentException>(() => FuzzProgram.GetDictionary(target));
    }

    private sealed class FormatCounter
    {
        public int Count { get; private set; }

        public override string ToString() => (++Count).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
