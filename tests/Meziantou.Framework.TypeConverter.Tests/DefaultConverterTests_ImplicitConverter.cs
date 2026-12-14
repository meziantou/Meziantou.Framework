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

    // Repeated conversions hit the implicit-operator cache; the cached MethodInfo must
    // keep producing correct results across calls and across converter instances.
    [Fact]
    public void TryConvert_ImplicitConverter_CachedAcrossCalls()
    {
        var cultureInfo = CultureInfo.InvariantCulture;
        for (var i = 0; i < 3; i++)
        {
            var converter = new DefaultConverter();
            Assert.True(converter.TryChangeType(new ImplicitConverter(), cultureInfo, out int value));
            Assert.Equal(1, value);
        }
    }

    // The cache key is (source type, target type). A different source type targeting the
    // same value type must still resolve its own operator.
    private sealed class ImplicitConverterToLong
    {
        public static implicit operator long(ImplicitConverterToLong _) => 7;
    }

    [Fact]
    public void TryConvert_ImplicitConverter_DifferentSourceTypeUsesOwnOperator()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        Assert.True(converter.TryChangeType(new ImplicitConverter(), cultureInfo, out int intValue));
        Assert.Equal(1, intValue);
        Assert.True(converter.TryChangeType(new ImplicitConverterToLong(), cultureInfo, out long longValue));
        Assert.Equal(7L, longValue);
    }
}
