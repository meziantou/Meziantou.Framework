namespace Meziantou.Framework.Globalization;

/// <summary>The rules of the locales of <see cref="PluralRulesData"/>, created on first use.</summary>
internal sealed class PluralRulesTable
{
    // The names of the table and the aliases have at most 3 subtags of 8 characters ("zh-min-nan", "pt-PT"), and the lookup of a
    // region needs the script before it ("pt-Latn-PT"): the next subtags are not read, so that the time does not depend on their number
    private const int MaximumSubtagCount = 4;
    private const int MaximumKeyLength = (MaximumSubtagCount * 9) - 1;

    private static readonly Lazy<Dictionary<string, PluralRanges>> Ranges = new(CreateRanges);
    private static readonly Lazy<PluralRulesTable> Cardinal = new(static () => new PluralRulesTable(PluralRuleType.Cardinal, PluralRulesData.Cardinal));
    private static readonly Lazy<PluralRulesTable> Ordinal = new(static () => new PluralRulesTable(PluralRuleType.Ordinal, PluralRulesData.Ordinal));

    private readonly Dictionary<string, PluralRules>.AlternateLookup<ReadOnlySpan<char>> _rules;
    private readonly PluralRules _root;

    private PluralRulesTable(PluralRuleType type, (string Locales, string Rules)[] data)
    {
        var rules = new Dictionary<string, PluralRules>(StringComparer.OrdinalIgnoreCase);
        foreach (var (locales, text) in data)
        {
            var ruleSet = new PluralRuleSet(text);
            foreach (var locale in locales.Split(' '))
            {
                // The ranges are the ones of the language: no locale has its own
                var separator = locale.IndexOf('-', StringComparison.Ordinal);
                var ranges = Ranges.Value.GetValueOrDefault(separator < 0 ? locale : locale[..separator]);
                rules.Add(locale, new PluralRules(locale, type, ruleSet, ranges));
            }
        }

        // The deprecated codes ("iw") have the rules of their replacement ("he"), or the ones of the root like it
        _root = rules["und"];
        foreach (var (aliases, locale) in PluralRulesData.Aliases)
        {
            var target = FindLongestPrefix(rules.GetAlternateLookup<ReadOnlySpan<char>>(), locale) ?? _root;
            foreach (var alias in aliases.Split(' '))
            {
                // A deprecated code that has its own rules keeps them
                rules.TryAdd(alias, target);
            }
        }

        _rules = rules.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public static PluralRulesTable Get(PluralRuleType type) => type switch
    {
        PluralRuleType.Cardinal => Cardinal.Value,
        PluralRuleType.Ordinal => Ordinal.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The type of the plural rules is not valid"),
    };

    public PluralRules Find(string locale)
    {
        Span<char> buffer = stackalloc char[MaximumKeyLength];
        var key = buffer[..CopyFirstSubtags(locale, buffer)];

        // The script does not change the rules of a region: "pt-Latn-PT" is "pt-PT"
        var scriptStart = key.IndexOf('-');
        if (scriptStart is > 0 and <= 8 && key[(scriptStart + 1)..].IndexOf('-') == 4)
        {
            var region = key[(scriptStart + 6)..];
            var regionEnd = region.IndexOf('-');
            if (regionEnd >= 0)
            {
                region = region[..regionEnd];
            }

            Span<char> languageRegion = stackalloc char[MaximumKeyLength];
            key[..(scriptStart + 1)].CopyTo(languageRegion);
            region.CopyTo(languageRegion[(scriptStart + 1)..]);
            if (_rules.TryGetValue(languageRegion[..(scriptStart + 1 + region.Length)], out var rules))
                return rules;
        }

        return FindLongestPrefix(_rules, key) ?? _root;
    }

    // Copies the first subtags of a tag, with "-" as the separator, and returns the length of the copy
    private static int CopyFirstSubtags(string locale, Span<char> destination)
    {
        var length = 0;
        var subtags = 0;
        for (var i = 0; i <= locale.Length; i++)
        {
            if (i == locale.Length || locale[i] is '-' or '_')
            {
                length = i;
                subtags++;
                if (subtags == MaximumSubtagCount || i >= destination.Length)
                    break;
            }

            if (i < locale.Length)
            {
                // The subtag is too long to be in the table: the previous ones are kept
                if (i >= destination.Length)
                    break;

                destination[i] = locale[i] is '_' ? '-' : locale[i];
            }
        }

        return length;
    }

    private static PluralRules? FindLongestPrefix(Dictionary<string, PluralRules>.AlternateLookup<ReadOnlySpan<char>> rules, ReadOnlySpan<char> key)
    {
        while (true)
        {
            if (rules.TryGetValue(key, out var result))
                return result;

            var separator = key.LastIndexOf('-');
            if (separator < 0)
                return null;

            key = key[..separator];
        }
    }

    private static Dictionary<string, PluralRanges> CreateRanges()
    {
        var result = new Dictionary<string, PluralRanges>(StringComparer.Ordinal);
        foreach (var (languages, text) in PluralRulesData.Ranges)
        {
            var ranges = new PluralRanges(text);
            foreach (var language in languages.Split(' '))
            {
                result.Add(language, ranges);
            }
        }

        return result;
    }
}
