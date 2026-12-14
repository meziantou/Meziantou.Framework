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

    private sealed class FormatCounter
    {
        public int Count { get; private set; }

        public override string ToString() => (++Count).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
