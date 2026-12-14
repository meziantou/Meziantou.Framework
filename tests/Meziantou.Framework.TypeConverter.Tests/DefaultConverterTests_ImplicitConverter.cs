namespace Meziantou.Framework.Tests;

public class DefaultConverterTests_ImplicitConverter
{
    private sealed class ImplicitConverter
    {
        public static implicit operator int(ImplicitConverter _) => 1;
    }

    [Fact]
    public void TryConvert_ImplicitConverter_01()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(new ImplicitConverter(), cultureInfo, out int value);
        Assert.True(converted);
        Assert.Equal(1, value);
    }

    private sealed class FromText(string text)
    {
        public string Text { get; } = text;

        public static implicit operator FromText(string text) => new(text);
    }

    // The operator is looked up once per pair of types
    [Fact]
    public void TryConvert_ImplicitConverter_RepeatedConversions()
    {
        var converter = new DefaultConverter();
        foreach (var text in new[] { "a", "b" })
        {
            Assert.True(converter.TryChangeType(text, CultureInfo.InvariantCulture, out FromText? value));
            Assert.Equal(text, value?.Text);

            // Same source type or same target type, but no operator
            Assert.False(converter.TryChangeType(text, CultureInfo.InvariantCulture, out ImplicitConverter? _));
            Assert.False(converter.TryChangeType(42, CultureInfo.InvariantCulture, out FromText? _));
        }
    }
}
