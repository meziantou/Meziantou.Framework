namespace Meziantou.Framework.InlineSnapshotTesting.Tests;
public sealed class SnapshotComparerTests
{
    [Fact]
    public void NormalizeLineEndingAndTabs()
    {
        var actual = SnapshotComparer.Default.NormalizeValue("ab\r\n  \n\tcd");
        Assert.Equal("ab\n\n    cd", actual);
    }

    [Theory]
    // Already normalized: LF only, no tabs, no whitespace-only lines
    [InlineData("", "")]
    [InlineData("ab", "ab")]
    [InlineData("ab\ncd", "ab\ncd")]
    [InlineData("ab\n\ncd", "ab\n\ncd")]
    [InlineData("ab\n", "ab\n")]
    [InlineData("a b  c", "a b  c")]
    // Line endings
    [InlineData("ab\r\ncd", "ab\ncd")]
    [InlineData("ab\rcd", "ab\ncd")]
    [InlineData("ab\u2028cd", "ab\ncd")]
    // Tabs become four spaces
    [InlineData("\tab", "    ab")]
    [InlineData("a\tb", "a    b")]
    // Whitespace-only lines keep their line break but lose their content
    [InlineData("ab\n  \ncd", "ab\n\ncd")]
    [InlineData("ab\n\t\ncd", "ab\n\ncd")]
    [InlineData("   ", "")]
    public void NormalizeValue_Cases(string value, string expected)
    {
        Assert.Equal(expected, SnapshotComparer.Default.NormalizeValue(value));
    }

    [Fact]
    public void NormalizeValue_ReturnsNullForNull()
    {
        Assert.Null(SnapshotComparer.Default.NormalizeValue(value: null));
    }

    [Fact]
    public void NormalizeValue_MatchesReferenceForAllShortValues()
    {
        // Every line break the normalization knows, the white spaces that are not line breaks, and a letter
        const string Alphabet = "a \t\n\r\f\v\u0085\u2028\u2029\u00A0\u3000";
        var buffer = new char[5];
        for (var length = 0; length <= buffer.Length; length++)
        {
            var count = (int)Math.Pow(Alphabet.Length, length);
            for (var i = 0; i < count; i++)
            {
                var n = i;
                for (var j = 0; j < length; j++)
                {
                    buffer[j] = Alphabet[n % Alphabet.Length];
                    n /= Alphabet.Length;
                }

                var value = new string(buffer, 0, length);
                Assert.Equal(ReferenceNormalize(value), SnapshotComparer.Default.NormalizeValue(value));
            }
        }

        static string ReferenceNormalize(string value)
        {
            var sb = new StringBuilder();
            var lineStart = 0;
            for (var i = 0; i <= value.Length; i++)
            {
                if (i < value.Length && value[i] is not ('\r' or '\n' or '\f' or '\u0085' or '\u2028' or '\u2029'))
                    continue;

                var line = value[lineStart..i];
                if (!string.IsNullOrWhiteSpace(line))
                {
                    sb.Append(line.Replace("\t", "    ", StringComparison.Ordinal));
                }

                if (i == value.Length)
                    break;

                sb.Append('\n');
                if (value[i] == '\r' && i + 1 < value.Length && value[i + 1] == '\n')
                {
                    i++;
                }

                lineStart = i + 1;
            }

            return sb.ToString();
        }
    }

    [Fact]
    public void NormalizeValue_IsIdempotent()
    {
        foreach (var value in new[] { "ab\r\n  \n\tcd", "ab\ncd", "", "   ", "a\tb\r\n\r\n" })
        {
            var once = SnapshotComparer.Default.NormalizeValue(value);
            Assert.Equal(once, SnapshotComparer.Default.NormalizeValue(once));
        }
    }
}
