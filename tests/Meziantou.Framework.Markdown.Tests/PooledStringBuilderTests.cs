namespace Meziantou.Framework.Markdown.Tests;

/// <summary>Tests of the builder of the <c>common</c> folder, which other libraries include too.</summary>
public sealed class PooledStringBuilderTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1000)]
    public void Append_GrowsFromAnyCapacity(int capacity)
    {
        using var builder = new PooledStringBuilder(capacity);
        var expected = new StringBuilder();
        for (var i = -200; i < 200; i++)
        {
            builder.Append(i).Append(',').Append("text").Append('x', 3).Append((string?)null).Append("");
            expected.Append(CultureInfo.InvariantCulture, $"{i},textxxx");
            Assert.Equal(expected.Length, builder.Length);
        }

        builder.Append(int.MinValue).Append(new string('y', 5000));
        expected.Append("-2147483648").Append('y', 5000);

        Assert.Equal(expected.ToString(), builder.ToString());
        Assert.Equal(expected.ToString(), builder.AsSpan().ToString());
        Assert.Equal('y', builder.LastChar);
    }

    [Fact]
    public void Empty()
    {
        using var builder = new PooledStringBuilder();

        Assert.Equal(0, builder.Length);
        Assert.Equal('\0', builder.LastChar);
        Assert.Equal("", builder.ToString());
    }

    [Fact]
    public void InsertRemoveTruncateClear()
    {
        using var builder = new PooledStringBuilder();
        builder.Insert(0, "bd");
        builder.Insert(1, "c");
        builder.Insert(0, "a");
        builder.Insert(4, "ef");
        Assert.Equal("abcdef", builder.ToString());

        builder.Remove(1, 2);
        Assert.Equal("adef", builder.ToString());

        builder.Truncate(2);
        Assert.Equal("ad", builder.ToString());

        builder.Clear();
        Assert.Equal("", builder.ToString());
    }

    [Fact]
    public void Dispose_BuilderCanBeUsedAgain()
    {
        using var builder = new PooledStringBuilder(16);
        builder.Append("first");
        builder.Dispose();
        builder.Dispose();
        Assert.Equal("", builder.ToString());

        builder.Append("second");
        Assert.Equal("second", builder.ToString());
    }
}
