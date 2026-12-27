using System.Text;

namespace Meziantou.Framework.EmbeddedConstantsGenerator.Tests;

public sealed class CSharpByteLiteralTests
{
    [Fact]
    public void DetectText_Text_WritesOneLiteralPerLine()
    {
        Assert.Equal("\n    \"abcd\"u8 +\n    \"ef\\\"\\\\\"u8 +\n    \"g\\n\"u8", Write("abcdef\"\\g\n"u8, bytesPerLine: 4));
    }

    [Fact]
    public void DetectText_CharacterDoesNotFitTheLine_IsNotSplit()
    {
        Assert.Equal("\n    \"ab\"u8 +\n    \"\u00E9c\"u8 +\n    \"\U0001F600\"u8 +\n    \"d\"u8", Write("ab\u00E9c\U0001F600d"u8, bytesPerLine: 3));
    }

    [Theory]
    [InlineData(3000, 32, 32)]
    [InlineData(50_000, 32, 512)]
    public void DetectText_LongText_LimitsTheNumberOfLiterals(int length, int bytesPerLine, int expectedBytesPerLine)
    {
        var lines = Write(Encoding.UTF8.GetBytes(new string('a', length)), bytesPerLine).Split(" +\n");

        Assert.InRange(lines.Length, 1, 128);
        Assert.Contains("\"" + new string('a', expectedBytesPerLine) + "\"u8", lines[0]);
    }

    [Fact]
    public void DetectText_InvalidUtf8_WritesNumbers()
    {
        Assert.Equal("\n    [\n        0x61, 0x62,\n        0xFF,\n    ]", Write([0x61, 0x62, 0xFF], bytesPerLine: 2));
    }

    [Theory]
    [InlineData("\u0001abc", true)]
    [InlineData("\u0001\u0002ab", false)]
    public void DetectText_ControlCharacters_WritesTextOnlyWhenTheyAreFew(string value, bool isText)
    {
        Assert.Equal(isText, Write(Encoding.UTF8.GetBytes(value), bytesPerLine: 32).EndsWith("\"u8", StringComparison.Ordinal));
    }

    [Fact]
    public void DoNotDetectText_Text_WritesNumbers()
    {
        Assert.Equal("\n    [\n        0x61, 0x62,\n    ]", Write("ab"u8, bytesPerLine: 32, detectText: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Empty_WritesAnEmptyCollection(bool detectText)
    {
        Assert.Equal(" []", Write([], bytesPerLine: 32, detectText));
    }

    private static string Write(ReadOnlySpan<byte> bytes, int bytesPerLine, bool detectText = true)
    {
        var sb = new StringBuilder();
        CSharpByteLiteral.AppendExpression(sb, bytes.ToArray(), "    ", bytesPerLine, detectText);
        return sb.ToString();
    }
}
