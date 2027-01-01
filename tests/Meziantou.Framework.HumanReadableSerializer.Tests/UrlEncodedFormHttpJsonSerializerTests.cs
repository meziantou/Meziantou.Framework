using Meziantou.Framework.HumanReadable.ValueFormatters;

namespace Meziantou.Framework.HumanReadable.Tests;
public sealed class UrlEncodedFormHttpJsonSerializerTests : SerializerTestsBase
{
    private static void AssertUrlSerialization(string url, UrlEncodedFormFormatterOptions options, string expected)
    {
        using var httpContent = new ByteArrayContent(Encoding.UTF8.GetBytes(url))
        {
            Headers =
            {
                ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded"),
            },
        };

        AssertSerialization(httpContent, new HumanReadableSerializerOptions().AddUrlEncodedFormFormatter(options), type: null, expected);
    }

    [Fact]
    public void PrettyFormat_OrderProperties_UnescapeValues1()
    {
        var options = new UrlEncodedFormFormatterOptions();
        AssertUrlSerialization("a=b&c=d&ab", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value:
              a: b
              ab:
              c: d
            """);
    }

    [Fact]
    public void PrettyFormat_OrderProperties_UnescapeValues2()
    {
        var options = new UrlEncodedFormFormatterOptions();
        AssertUrlSerialization("a=b&c=d", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value:
              a: b
              c: d
            """);
    }

    [Fact]
    public void PrettyFormat_OrderProperties_UnescapeValues3()
    {
        var options = new UrlEncodedFormFormatterOptions();
        AssertUrlSerialization("a%22=b%22&c%26=d+fs", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value:
              a": b"
              c&: d fs
            """);
    }

    [Fact]
    public void PrettyFormat_OrderProperties()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = false };
        AssertUrlSerialization("a%22=b%22&c%26=d+fs", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value:
              a%22: b%22
              c%26: d+fs
            """);
    }

    [Fact]
    public void PrettyFormat()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = false, OrderProperties = false };
        AssertUrlSerialization("z=b&a=d", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value:
              z: b
              a: d
            """);
    }

    [Fact]
    public void OrderProperties()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = false, OrderProperties = true, PrettyFormat = false };
        AssertUrlSerialization("z=b&a=d", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value: a=d&z=b
            """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrderProperties_RepeatedNames_KeepTheOrderOfTheirValues(bool unescapeValues)
    {
        AssertUrlSerialization("b=1&a=2&a=1", new UrlEncodedFormFormatterOptions { UnescapeValues = unescapeValues }, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value:
              a: 2
              a: 1
              b: 1
            """);
        AssertUrlSerialization("b=1&a=2&a=1", new UrlEncodedFormFormatterOptions { UnescapeValues = unescapeValues, PrettyFormat = false }, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value: a=2&a=1&b=1
            """);
    }

    [Fact]
    public void UnescapeValues_WithoutPrettyFormatAndOrderProperties()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = true, OrderProperties = false, PrettyFormat = false };
        AssertUrlSerialization("z=one+two&&a=%22%26&b", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value: z=one two&a="%26&b=
            """);
    }

    [Fact]
    public void NoFormatting_KeepsTheRawText()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = false, OrderProperties = false, PrettyFormat = false };
        AssertUrlSerialization("z=one+two&&a=%22%26&b", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value: z=one+two&&a=%22%26&b
            """);
    }

    [Fact]
    public void LeadingSpacesOfTheNames_AreKept()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = false, PrettyFormat = false, OrderProperties = true };
        AssertUrlSerialization("a=1& a=2&+a=3& b", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value:  a=2& b=&+a=3&a=1
            """);

        // A leading space and a leading + are the same character
        options = new UrlEncodedFormFormatterOptions { OrderProperties = false, PrettyFormat = false };
        AssertUrlSerialization("a=1& a=2&+a=3& b", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value: a=1& a=2& a=3& b=
            """);
    }

    [Fact]
    public void OrderProperties_UnescapeValues_KeepsSeparatorsEscaped()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = true, OrderProperties = true, PrettyFormat = false };
        AssertUrlSerialization("z=a%26b%3Dc%2Bd+e&a=%25", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value: a=%25&z=a%26b%3Dc%2Bd e
            """);
    }

    [Fact]
    public void OrderProperties_EscapedValues_KeptAsIs()
    {
        var options = new UrlEncodedFormFormatterOptions { UnescapeValues = false, OrderProperties = true, PrettyFormat = false };
        AssertUrlSerialization("z=a%26b+c&a=%25", options, """
            Headers:
              Content-Type: application/x-www-form-urlencoded
            Value: a=%25&z=a%26b+c
            """);
    }
}
