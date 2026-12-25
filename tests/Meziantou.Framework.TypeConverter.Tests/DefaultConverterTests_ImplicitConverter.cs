using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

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

    // Only looks up the implicit operators: TypeDescriptor has its own caches
    private sealed class ImplicitOperatorConverter : DefaultConverter
    {
        public bool TryConvert(object input, Type conversionType) => TryConvertUsingImplicitConverter(input, conversionType, CultureInfo.InvariantCulture, out _);
    }

    public enum CollectibleTypeUsage
    {
        Source,
        Target,
        SourceTypeArgument,
        TargetTypeArgument,
    }

    // The cache of the operators must not keep the types of a collectible assembly alive
    [Theory]
    [InlineData(CollectibleTypeUsage.Source)]
    [InlineData(CollectibleTypeUsage.Target)]
    [InlineData(CollectibleTypeUsage.SourceTypeArgument)]
    [InlineData(CollectibleTypeUsage.TargetTypeArgument)]
    public void TryConvert_ImplicitConverter_DoesNotPreventAssemblyUnloading(CollectibleTypeUsage usage)
    {
        var reference = ConvertCollectibleType(usage);
        for (var i = 0; i < 20 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);
    }

    // Not inlined, so that no local of the caller keeps the type alive
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ConvertCollectibleType(CollectibleTypeUsage usage)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("CollectibleAssembly"), AssemblyBuilderAccess.RunAndCollect);
        var type = assembly.DefineDynamicModule("CollectibleAssembly").DefineType("CollectibleType", TypeAttributes.Public).CreateType();
        Assert.True(type.IsCollectible);

        var (input, conversionType) = usage switch
        {
            CollectibleTypeUsage.Source => (Activator.CreateInstance(type)!, typeof(ImplicitConverter)),
            CollectibleTypeUsage.Target => (new ImplicitConverter(), type),
            CollectibleTypeUsage.SourceTypeArgument => (Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!, typeof(ImplicitConverter)),
            CollectibleTypeUsage.TargetTypeArgument => (new ImplicitConverter(), typeof(List<>).MakeGenericType(type)),
            _ => throw new ArgumentOutOfRangeException(nameof(usage)),
        };

        Assert.False(new ImplicitOperatorConverter().TryConvert(input, conversionType));
        return new WeakReference(type);
    }

    private sealed class Email(string address)
    {
        public string Address { get; } = address;

        public static implicit operator Email(string address) => address.Contains('@', StringComparison.Ordinal) ? new(address) : throw new ArgumentException("Not an email", nameof(address));
    }

    [Fact]
    public void TryConvert_ImplicitConverter_ThrowingOperator_IsNotConverted()
    {
        var converter = new DefaultConverter();
        Assert.True(converter.TryChangeType("sample@example.com", CultureInfo.InvariantCulture, out Email? value));
        Assert.Equal("sample@example.com", value?.Address);

        Assert.False(converter.TryChangeType("abc", CultureInfo.InvariantCulture, out value));
        Assert.Null(value);

        var defaultValue = new Email("default@example.com");
        Assert.Same(defaultValue, converter.ChangeType("abc", defaultValue, CultureInfo.InvariantCulture));
    }
}
