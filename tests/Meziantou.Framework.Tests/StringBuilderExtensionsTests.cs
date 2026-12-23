namespace Meziantou.Framework.Tests;

public class StringBuilderExtensionsTests
{
    [Fact]
    public void AppendInvariant_FormattableString()
    {
        CultureInfoUtilities.UseCulture("sv-SE", () =>
        {
            var actual = new StringBuilder().AppendInvariant($"test{-42}").ToString();
            Assert.Equal("test-42", actual);
        });

        CultureInfoUtilities.UseCulture("en-US", () =>
        {
            var actual = new StringBuilder().AppendInvariant($"test{-42}").ToString();
            Assert.Equal("test-42", actual);
        });
    }

    [Theory]
    [InlineData("", 'a', false)]
    [InlineData("abc", 'c', true)]
    [InlineData("abc", 'd', false)]
    public void EndsWith_Test(string str, char c, bool expected)
    {
        var actual = new StringBuilder(str).EndsWith(c);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("", 'a', false)]
    [InlineData("abc", 'a', true)]
    [InlineData("abc", 'c', false)]
    public void StartsWith_Test(string str, char c, bool expected)
    {
        var actual = new StringBuilder(str).StartsWith(c);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("", 'a', "")]
    [InlineData("abc", 'a', "bc")]
    [InlineData("aaabc", 'a', "bc")]
    [InlineData("a", 'a', "")]
    [InlineData("aaa", 'a', "")]
    [InlineData("abc", 'b', "abc")]
    public void TrimStart(string str, char c, string expected)
    {
        var actual = new StringBuilder(str);
        actual.TrimStart(c);
        Assert.Equal(expected, actual.ToString());
    }

    [Theory]
    [InlineData("", 'a', "")]
    [InlineData("abc", 'c', "ab")]
    [InlineData("abccc", 'c', "ab")]
    [InlineData("c", 'c', "")]
    [InlineData("ccc", 'c', "")]
    [InlineData("abc", 'b', "abc")]
    public void TrimEnd(string str, char c, string expected)
    {
        var actual = new StringBuilder(str);
        actual.TrimEnd(c);
        Assert.Equal(expected, actual.ToString());
    }

    [Theory]
    [InlineData("", 'a', "")]
    [InlineData("abc", 'c', "ab")]
    [InlineData("cccabccc", 'c', "ab")]
    [InlineData("cccacbccc", 'c', "acb")]
    [InlineData("a", 'a', "")]
    [InlineData("aaa", 'a', "")]
    [InlineData("abc", 'b', "abc")]
    public void Trim(string str, char c, string expected)
    {
        var actual = new StringBuilder(str);
        actual.Trim(c);
        Assert.Equal(expected, actual.ToString());
    }

    [Fact]
    public void Documentation_StartsWithAndTrim()
    {
        #region StringBuilderExtensions_StartsWithAndTrim
        var sb = new StringBuilder();
        foreach (var item in new[] { "apple", "banana", "cherry" })
        {
            sb.Append(item).Append(',');
        }

        // Check and remove the trailing separator without converting the builder to a string
        Assert.True(sb.EndsWith(','));
        sb.TrimEnd(',');
        Assert.Equal("apple,banana,cherry", sb.ToString());
        Assert.True(sb.StartsWith("apple"));
        #endregion
    }

    [Fact]
    public void Documentation_AppendInvariant()
    {
        #region StringBuilderExtensions_AppendInvariant
        var sb = new StringBuilder();

        // The values are formatted with the invariant culture, whatever the current culture
        sb.AppendInvariant(1234.5).Append(' ');
        sb.AppendInvariant($"{0.25:P0} of {1000:N0}").Append(' ');
        sb.AppendFormatInvariant("{0:F2}", 3.14159);

        Assert.Equal("1234.5 25 % of 1,000 3.14", sb.ToString());
        #endregion
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("aaaaaaaaaaaaaaaaaaaabaaaaaaaaaaaaaaaaaaa")]
    [InlineData("baaaaaaaaaaaaaaaaaaab")]
    public void Trim_SeveralChunks(string text)
    {
        for (var capacity = 1; capacity < 20; capacity++)
        {
            Assert.Equal(text is ['a', ..], Create().StartsWith('a'));
            Assert.Equal(text is [.., 'a'], Create().EndsWith('a'));

            var sb = Create();
            sb.TrimStart('a');
            Assert.Equal(text.TrimStart('a'), sb.ToString());

            sb = Create();
            sb.TrimEnd('a');
            Assert.Equal(text.TrimEnd('a'), sb.ToString());

            sb = Create();
            sb.Trim('a');
            Assert.Equal(text.Trim('a'), sb.ToString());

            StringBuilder Create()
            {
                var result = new StringBuilder(capacity);
                foreach (var c in text)
                {
                    result.Append(c);
                }

                return result;
            }
        }
    }

    [Fact]
    public void AppendInvariant_Numbers()
    {
        CultureInfoUtilities.UseCulture("sv-SE", () =>
        {
            var sb = new StringBuilder();
            sb.AppendInvariant((byte)1).AppendInvariant((sbyte)-2).AppendInvariant((short)-3).AppendInvariant((ushort)4)
                .AppendInvariant(-5).AppendInvariant(6u).AppendInvariant(-7L).AppendInvariant(8ul)
                .AppendInvariant(-1.5f).AppendInvariant(-2.5d).AppendInvariant(-3.5m).AppendInvariant(double.NegativeInfinity)
                .AppendInvariant((int?)null).AppendInvariant((int?)-9).AppendInvariant((double?)null).AppendInvariant((double?)-0.25);
            Assert.Equal("1-2-34-56-78-1.5-2.5-3.5-Infinity-9-0.25", sb.ToString());
        });
    }

    [Fact]
    public void AppendInvariant_Numbers_DoNotAllocate()
    {
        var sb = new StringBuilder(capacity: 10_000);
        Append(sb);
        sb.Clear();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            Append(sb);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        static void Append(StringBuilder sb)
        {
            sb.AppendInvariant(int.MinValue).AppendInvariant(long.MaxValue).AppendInvariant(1.25d).AppendInvariant(1.25m).AppendInvariant((int?)42);
        }
    }
}
