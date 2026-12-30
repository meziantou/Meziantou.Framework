using System.Diagnostics;
using System.Globalization;

namespace Meziantou.Framework.Tests;

public sealed class HyphenatorRegistryTests
{
    private static HyphenatorRegistry CreateRegistry(params string[] languages)
    {
        var registry = new HyphenatorRegistry();
        foreach (var language in languages)
        {
            registry.Register(language, Hyphenator.Parse("a1b"));
        }

        return registry;
    }

    [Fact]
    public void ReadmeExample_Registry()
    {
        #region HyphenatorRegistry_Register
        // Or HyphenatorRegistry.Default, the registry of the application
        var registry = new HyphenatorRegistry();

        // The factory is called the first time the language is used: use Hyphenator.Load to read the patterns from a file
        registry.Register("en-us", () => Hyphenator.Parse("hy3ph he2n hena4 hen5at 1na n2at 1tio 2io"));

        Span<int> positions = stackalloc int[32];
        var count = registry.Get("en")!.Hyphenate("hyphenation", positions);
        Assert.Equal<int>([2, 6], positions[..count]); // hy-phen-ation
        Assert.Null(registry.Get("ja"));
        #endregion
    }

    [Theory]
    [InlineData("cs", "cs", "cs")]
    [InlineData("cs", "CS", "cs")]
    [InlineData("cs", "cs-CZ", "cs")]
    [InlineData("cs", "cs-Latn-CZ-x-private", "cs")]
    [InlineData("cs", "csb", null)]
    [InlineData("cs", "c", null)]
    [InlineData("cs", "-cs", null)]
    [InlineData("cs", "", null)]
    [InlineData("cs", null, null)]
    [InlineData("en", "en-US", "en")] // no en-us: the prefixes of the tag
    [InlineData("en en-us", "en-US", "en-us")]
    [InlineData("en en-us", "en", "en")] // the tag itself is before the fallback of Chrome
    [InlineData("en-us en-gb", "en", "en-us")]
    [InlineData("en-us en-gb", "en-AU", "en-gb")]
    [InlineData("en-us en-gb en-AU", "en-au", "en-AU")] // the language as it is registered
    [InlineData("de", "de-DE", "de")]
    [InlineData("de de-1996", "de-DE", "de-1996")]
    [InlineData("de-1901", "de-1901-x-private", "de-1901")]
    [InlineData("nb", "no-NO", "nb")]
    public void ResolveLanguage(string languages, string? language, string? expected)
    {
        var registry = CreateRegistry(languages.Split(' '));
        Assert.Equal(expected, registry.ResolveLanguage(language));
        Assert.Equal(expected is not null, registry.TryGet(language, out var hyphenator));
        Assert.Same(hyphenator, registry.Get(language));
        Assert.Same(registry.Get(expected), hyphenator);
    }

    [Fact]
    public void Register_ReplacesTheHyphenatorOfTheLanguage()
    {
        var registry = CreateRegistry("fr", "cs");
        var hyphenator = Hyphenator.Parse("c1d");
        registry.Register("FR", hyphenator);

        Assert.Same(hyphenator, registry.Get("fr"));
        Assert.Equal(["cs", "fr"], registry.Languages);
    }

    [Fact]
    public void Register_InvalidArguments()
    {
        var registry = new HyphenatorRegistry();
        Assert.Throws<ArgumentNullException>(() => registry.Register(null!, Hyphenator.Parse("a1b")));
        Assert.Throws<ArgumentException>(() => registry.Register("", Hyphenator.Parse("a1b")));
        Assert.Throws<ArgumentNullException>(() => registry.Register("cs", (Hyphenator)null!));
        Assert.Throws<ArgumentNullException>(() => registry.Register("cs", (Func<Hyphenator>)null!));
        Assert.Empty(registry.Languages);
        Assert.Null(registry.Get("cs"));
    }

    [Fact]
    public void Factory_IsCalledOnceOnFirstUse()
    {
        var count = 0;
        var registry = new HyphenatorRegistry();
        registry.Register("cs", () =>
        {
            Interlocked.Increment(ref count);
            return Hyphenator.Parse("a1b");
        });

        Assert.Equal("cs", registry.ResolveLanguage("cs-CZ"));
        Assert.Equal(["cs"], registry.Languages);
        Assert.Equal(0, count);

        var hyphenators = new Hyphenator?[64];
        Parallel.For(0, hyphenators.Length, i => hyphenators[i] = registry.Get("cs-CZ"));
        Assert.Equal(1, count);
        Assert.All(hyphenators, hyphenator => Assert.Same(hyphenators[0], hyphenator));
    }

    [Fact]
    public void Factory_Throws()
    {
        var registry = new HyphenatorRegistry();
        registry.Register("cs", () => Hyphenator.Parse("a{"));
        Assert.Throws<FormatException>(() => registry.Get("cs"));
        Assert.Throws<FormatException>(() => registry.TryGet("cs", out _));
        Assert.Equal("cs", registry.ResolveLanguage("cs"));
    }

    [Fact]
    public void Register_DuringLookups()
    {
        var registry = CreateRegistry("en");
        Parallel.For(0, 1000, i =>
        {
            var language = "x" + new string('a', i % 50) + i.ToString(CultureInfo.InvariantCulture);
            registry.Register(language, Hyphenator.Parse("a1b"));
            Assert.Equal(language, registry.ResolveLanguage(language + "-FR"));
            Assert.Equal("en", registry.ResolveLanguage("en-US"));
        });
        Assert.Equal(1001, registry.Languages.Count);
    }

    // The prefixes of the language tag are not copied or hashed for each subtag: a quadratic search takes minutes
    [Fact(DisableParallelization = true)]
    public void LongTag_IsSearchedInLinearTime()
    {
        var registry = CreateRegistry("en-us", "cs");
        var subtags = string.Concat(Enumerable.Repeat("-a", 500_000));
        var stopwatch = Stopwatch.StartNew();
        Assert.Equal("en-us", registry.ResolveLanguage("en-US" + subtags));
        Assert.Equal("cs", registry.ResolveLanguage("cs" + subtags));
        Assert.Null(registry.ResolveLanguage("zz" + subtags));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"{stopwatch.Elapsed}");
    }
}
