namespace Meziantou.Framework.Globalization;

/// <summary>The rules of the locales of <see cref="PluralRulesData"/>, created on first use.</summary>
internal sealed class PluralRulesTable
{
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

        _rules = rules.GetAlternateLookup<ReadOnlySpan<char>>();
        _root = rules["und"];
    }

    public static PluralRulesTable Get(PluralRuleType type) => type switch
    {
        PluralRuleType.Cardinal => Cardinal.Value,
        PluralRuleType.Ordinal => Ordinal.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The type of the plural rules is not valid"),
    };

    public PluralRules Find(string locale)
    {
        var key = locale.Replace('_', '-').AsSpan();
        while (true)
        {
            if (_rules.TryGetValue(key, out var rules))
                return rules;

            var separator = key.LastIndexOf('-');
            if (separator < 0)
                return _root;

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
