namespace Meziantou.Framework.Globalization;

/// <summary>The conditions of the categories of a language, shared by the languages that have the same rules. They are parsed on first use.</summary>
internal sealed class PluralRuleSet
{
    private readonly string _rules;
    private Content? _content;

    /// <param name="rules">The rules of the categories other than "other", in the order of the categories: <c>one:i = 1 and v = 0|few:...</c>.</param>
    public PluralRuleSet(string rules) => _rules = rules;

    public IReadOnlyList<PluralCategory> Categories => GetContent().Categories;

    public PluralCategory Select(in PluralOperands operands)
    {
        foreach (var (category, condition) in GetContent().Rules)
        {
            if (condition.Matches(operands))
                return category;
        }

        return PluralCategory.Other;
    }

    private Content GetContent() => Volatile.Read(ref _content) ?? Interlocked.CompareExchange(ref _content, Parse(_rules), comparand: null) ?? _content;

    private static Content Parse(string text)
    {
        var rules = new List<(PluralCategory Category, PluralCondition Condition)>();
        foreach (var rule in text.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = rule.IndexOf(':', StringComparison.Ordinal);
            rules.Add((ParseCategory(rule[..separator]), PluralCondition.Parse(rule[(separator + 1)..])));
        }

        return new Content([.. rules], Array.AsReadOnly([.. rules.Select(rule => rule.Category), PluralCategory.Other]));
    }

    public static PluralCategory ParseCategory(string name) => name switch
    {
        "zero" => PluralCategory.Zero,
        "one" => PluralCategory.One,
        "two" => PluralCategory.Two,
        "few" => PluralCategory.Few,
        "many" => PluralCategory.Many,
        "other" => PluralCategory.Other,
        _ => throw new FormatException("Invalid plural category: " + name),
    };

    private sealed record Content((PluralCategory Category, PluralCondition Condition)[] Rules, IReadOnlyList<PluralCategory> Categories);
}
