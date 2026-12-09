using Meziantou.DnsProxy.Proxy;

namespace Meziantou.Framework.DnsProxy.Tests;

public sealed class DnsNameConverterTests
{
    [Theory]
    [InlineData("www.example.com", "www.example.com")]
    [InlineData("www.example.com.", "www.example.com.")]
    [InlineData("", "")]
    [InlineData(@"My\032Printer._ipp._tcp.local", "My Printer._ipp._tcp.local")]
    [InlineData(@"back\\slash.example", @"back\slash.example")]
    [InlineData(@"\(paren\).example", "(paren).example")]
    [InlineData(@"\097\098c.example", "abc.example")]
    public void TryConvertToServerName_DecodesTheEscapeSequences(string name, string expected)
    {
        Assert.True(DnsNameConverter.TryConvertToServerName(name, out var result));
        Assert.Equal(expected, result);
    }

    [Fact]
    public void TryConvertToServerName_ControlCharacters_AreDecoded()
    {
        // The NSEC records of "black lies" (RFC 4470) name the next owner \000.<name>
        Assert.True(DnsNameConverter.TryConvertToServerName(@"\000\031\127.example", out var result));
        Assert.Equal(new string([(char)0, (char)31, (char)127]) + ".example", result);
    }

    [Fact]
    public void TryConvertToServerName_LabelOf63EscapedBytes_IsDecodedTo63Characters()
    {
        var name = string.Concat(Enumerable.Repeat(@"\032", 63)) + ".example";

        Assert.True(DnsNameConverter.TryConvertToServerName(name, out var result));
        Assert.Equal(new string(' ', 63) + ".example", result);
    }

    [Theory]
    [InlineData(@"My\.Printer._ipp._tcp.local")] // A label holding a dot
    [InlineData(@"caf\233.example")] // A byte above 0x7F
    [InlineData("café.example")]
    [InlineData(@"example\")]
    [InlineData(@"a\1.example")]
    [InlineData(@"a\12.example")]
    [InlineData(@"a\256.example")]
    public void TryConvertToServerName_NameThatDnsServerCannotRepresent_ReturnsFalse(string name)
    {
        Assert.False(DnsNameConverter.TryConvertToServerName(name, out var result));
        Assert.Null(result);
    }

    [Theory]
    [InlineData("www.example.com", "www.example.com")]
    [InlineData("", "")]
    [InlineData("My Printer._ipp._tcp.local", @"My\032Printer._ipp._tcp.local")]
    [InlineData(@"back\slash.example", @"back\\slash.example")]
    [InlineData(@"a\.b", @"a\\.b")]
    public void ConvertToClientName_EscapesTheCharactersOfThePresentationFormat(string name, string expected)
    {
        Assert.Equal(expected, DnsNameConverter.ConvertToClientName(name));
    }

    [Fact]
    public void ConvertToClientName_ControlCharacters_AreEscapedAsDecimal()
    {
        var name = new string([(char)0, (char)31, (char)127]) + ".example";

        Assert.Equal(@"\000\031\127.example", DnsNameConverter.ConvertToClientName(name));
    }
}
