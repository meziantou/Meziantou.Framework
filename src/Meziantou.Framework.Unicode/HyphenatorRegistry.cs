using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework;

/// <summary>Finds the hyphenator of a language among the ones that are registered.</summary>
/// <remarks>
/// <para>
/// No hyphenator is registered at first. The <c>Meziantou.Framework.Unicode.Hyphenation</c> package registers the dictionaries of 46
/// languages with <c>HyphenationDictionaries.Register()</c>, and <see cref="Register(string, Hyphenator)"/> adds the patterns of
/// another language, or replaces the ones of a language.
/// </para>
/// <para>The hyphenator of a BCP 47 language tag is the first one that is registered among, in any case:</para>
/// <list type="number">
/// <item><description>The tag itself.</description></item>
/// <item><description>The language that Chrome uses for the tag: <c>en</c> is <c>en-us</c>, <c>en-AU</c> is <c>en-gb</c>, <c>de-DE</c> is <c>de-1996</c>, <c>pt-BR</c> is <c>pt</c>.</description></item>
/// <item><description>The tag without its last subtags, from the longest to the shortest: <c>en-US</c> is <c>en</c> when <c>en-us</c> is not registered.</description></item>
/// </list>
/// <para>An instance can be used by several threads at the same time.</para>
/// </remarks>
public sealed class HyphenatorRegistry
{
    /// <summary>
    /// The language fallbacks of Chrome (<c>HyphenationMinikin::CreateLocaleFallbackMap</c>, from CLDR as compiled by Android): the
    /// language of a locale, and the one used when the locale is exactly the key ("en" is en-us, "en-AU" is en-gb). Serbian is
    /// added (written in Cyrillic by default, CLDR likelySubtags).
    /// </summary>
    private static readonly FrozenDictionary<string, (string Locale, string? ExactMatch)> LocaleFallbacks = new Dictionary<string, (string, string?)>(StringComparer.OrdinalIgnoreCase)
    {
        // The English locales that fall back to en-US; the other English locales are en-gb, except "en" for the interoperability
        ["en-AS"] = ("en-us", null),
        ["en-GU"] = ("en-us", null),
        ["en-MH"] = ("en-us", null),
        ["en-MP"] = ("en-us", null),
        ["en-PR"] = ("en-us", null),
        ["en-UM"] = ("en-us", null),
        ["en-VI"] = ("en-us", null),
        ["en"] = ("en-gb", "en-us"),

        // German: the 1996 orthography by default; Liechtenstein uses the Swiss rules for the 1901 orthography
        ["de"] = ("de-1996", null),
        ["de-LI-1901"] = ("de-ch-1901", null),
        ["no"] = ("nb", null),
        ["mn"] = ("mn-cyrl", null),
        ["sr"] = ("sr-cyrl", null),

        // The Indic patterns are script-based
        ["und-Beng"] = ("bn", null),
        ["und-Deva"] = ("hi", null),
        ["und-Gujr"] = ("gu", null),
        ["und-Guru"] = ("pa", null),
        ["und-Knda"] = ("kn", null),
        ["und-Mlym"] = ("ml", null),
        ["und-Orya"] = ("or", null),
        ["und-Taml"] = ("ta", null),
        ["und-Telu"] = ("te", null),

        // The locales of dictionaries that do not fall back
        ["de-1901"] = ("de-1901", null),
        ["de-1996"] = ("de-1996", null),
        ["de-ch-1901"] = ("de-ch-1901", null),
        ["en-gb"] = ("en-gb", null),
        ["en-us"] = ("en-us", null),
        ["mn-cyrl"] = ("mn-cyrl", null),
        ["sr-cyrl"] = ("sr-cyrl", null),
        ["sr-latn"] = ("sr-latn", null),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, (string Locale, string? ExactMatch)>.AlternateLookup<ReadOnlySpan<char>> LocaleFallbackLookup = LocaleFallbacks.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>The length of the longest locale of <see cref="LocaleFallbacks"/>: the longer prefixes of a language tag are not looked up.</summary>
    private static readonly int MaxLocaleFallbackLength = LocaleFallbacks.Keys.Max(key => key.Length);

    private readonly ConcurrentDictionary<string, Lazy<Hyphenator>> _hyphenators;
    private readonly ConcurrentDictionary<string, Lazy<Hyphenator>>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    // The length of the longest registered language: the longer prefixes of a language tag are not looked up
    private int _maxLanguageLength;

    /// <summary>Initializes a new instance of the <see cref="HyphenatorRegistry"/> class, without any hyphenator.</summary>
    public HyphenatorRegistry()
    {
        _hyphenators = new(StringComparer.OrdinalIgnoreCase);
        _lookup = _hyphenators.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>Gets the registry of the application. It is empty until the application registers hyphenators.</summary>
    public static HyphenatorRegistry Default { get; } = new();

    /// <summary>Gets the languages that are registered when the property is read, sorted.</summary>
    public IReadOnlyCollection<string> Languages => [.. _hyphenators.Keys.Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Registers the hyphenator of a language. It replaces the one that is registered for the same language.</summary>
    /// <param name="language">The BCP 47 tag of the language, such as <c>cs</c> or <c>en-us</c>. Its case does not matter.</param>
    /// <param name="hyphenator">The hyphenator.</param>
    /// <exception cref="ArgumentNullException"><paramref name="language"/> or <paramref name="hyphenator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="language"/> is empty.</exception>
    public void Register(string language, Hyphenator hyphenator)
    {
        ArgumentException.ThrowIfNullOrEmpty(language);
        ArgumentNullException.ThrowIfNull(hyphenator);
        Register(language, new Lazy<Hyphenator>(hyphenator));
    }

    /// <summary>Registers the hyphenator of a language, created the first time it is used. It replaces the one that is registered for the same language.</summary>
    /// <param name="language">The BCP 47 tag of the language, such as <c>cs</c> or <c>en-us</c>. Its case does not matter.</param>
    /// <param name="factory">The function that creates the hyphenator. It is called at most once: when it throws, every use of the language throws the same exception.</param>
    /// <exception cref="ArgumentNullException"><paramref name="language"/> or <paramref name="factory"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="language"/> is empty.</exception>
    public void Register(string language, Func<Hyphenator> factory)
    {
        ArgumentException.ThrowIfNullOrEmpty(language);
        ArgumentNullException.ThrowIfNull(factory);
        Register(language, new Lazy<Hyphenator>(factory, LazyThreadSafetyMode.ExecutionAndPublication));
    }

    private void Register(string language, Lazy<Hyphenator> hyphenator)
    {
        // The length is written first, so that a language that is registered is always found
        var length = Volatile.Read(ref _maxLanguageLength);
        while (language.Length > length)
        {
            var current = Interlocked.CompareExchange(ref _maxLanguageLength, language.Length, length);
            if (current == length)
                break;

            length = current;
        }

        _hyphenators[language] = hyphenator;
    }

    /// <summary>Returns the hyphenator of a language, or <see langword="null"/> when the language is empty or has no hyphenator.</summary>
    /// <param name="language">A BCP 47 language tag, in any case.</param>
    /// <returns>The hyphenator of the language, or <see langword="null"/>.</returns>
    public Hyphenator? Get(string? language) => TryFind(language, out _, out var hyphenator) ? hyphenator.Value : null;

    /// <summary>Gets the hyphenator of a language.</summary>
    /// <param name="language">A BCP 47 language tag, in any case.</param>
    /// <param name="hyphenator">The hyphenator of the language, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the language has a hyphenator.</returns>
    public bool TryGet(string? language, [NotNullWhen(true)] out Hyphenator? hyphenator)
    {
        hyphenator = Get(language);
        return hyphenator is not null;
    }

    /// <summary>Returns the registered language whose hyphenator is the one of a language, such as <c>en-gb</c> for <c>en-AU</c>, without creating the hyphenator.</summary>
    /// <param name="language">A BCP 47 language tag, in any case.</param>
    /// <returns>The language, as it was registered, or <see langword="null"/> when the language is empty or has no hyphenator.</returns>
    public string? ResolveLanguage(string? language) => TryFind(language, out var registeredLanguage, out _) ? registeredLanguage : null;

    private bool TryFind(string? language, [NotNullWhen(true)] out string? registeredLanguage, [NotNullWhen(true)] out Lazy<Hyphenator>? hyphenator)
    {
        registeredLanguage = null;
        hyphenator = null;
        var maxLength = Volatile.Read(ref _maxLanguageLength);
        if (string.IsNullOrEmpty(language) || maxLength == 0)
            return false;

        if (language.Length <= maxLength && _lookup.TryGetValue(language, out registeredLanguage, out hyphenator))
            return true;

        // HyphenationMinikin::MapLocale: the mapped locale is mapped again until it does not change
        var locale = language;
        for (var i = 0; i < 4; i++)
        {
            var mapped = MapLocale(locale);
            if (string.Equals(mapped, locale, StringComparison.OrdinalIgnoreCase))
                break;

            locale = mapped;
        }

        if (_lookup.TryGetValue(locale, out registeredLanguage, out hyphenator))
            return true;

        // Only the prefixes that can be registered are looked up, so a long language tag is searched in linear time
        var prefix = language.AsSpan();
        while (true)
        {
            var lastHyphen = prefix.LastIndexOf('-');
            if (lastHyphen <= 0)
                return false;

            prefix = prefix[..lastHyphen];
            if (prefix.Length <= maxLength && _lookup.TryGetValue(prefix, out registeredLanguage, out hyphenator))
                return true;
        }
    }

    /// <summary>The language of Chrome for a locale: the fallback of the locale or of its prefixes, or its first subtag.</summary>
    private static string MapLocale(string locale)
    {
        // The prefixes are spans, and only the ones that can be a locale of the fallbacks are looked up, so a long language
        // tag with many subtags is mapped in linear time
        var mapped = locale.AsSpan();
        while (true)
        {
            if (mapped.Length <= MaxLocaleFallbackLength && LocaleFallbackLookup.TryGetValue(mapped, out var fallback))
                return fallback.ExactMatch is not null && mapped.Length == locale.Length ? fallback.ExactMatch : fallback.Locale;

            var lastHyphen = mapped.LastIndexOf('-');
            if (lastHyphen <= 0)
                return mapped.Length == locale.Length ? locale : mapped.ToString();

            mapped = mapped[..lastHyphen];
        }
    }
}
