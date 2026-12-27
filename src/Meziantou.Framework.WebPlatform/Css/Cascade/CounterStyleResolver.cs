using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

/// <summary>
/// Resolves the counter style names of a document to counter styles (https://drafts.csswg.org/css-counter-styles-3/#counter-styles)
/// and generates the representations of the counter values. A name is a tree-scoped reference: the @counter-style rules of the
/// tree of the style sheet that uses the name, then the ones of the trees of the shadow hosts, then the predefined counter
/// styles; an unknown name is the decimal style.
/// </summary>
/// <remarks>
/// The counter styles are created from the rules when they are first used, and kept for the life of the resolver, which is
/// created for each box tree: the rules may change between two layouts.
/// </remarks>
internal sealed class CounterStyleResolver
{
    private readonly StyleEngine _engine;
    private readonly Dictionary<(Node Scope, string Name), CounterStyle> _styles = [];

    public CounterStyleResolver(StyleEngine engine)
    {
        _engine = engine;
    }

    /// <summary>Returns the counter style with the name, which is looked up from a tree (the document when null); the decimal style when there is none.</summary>
    public CounterStyle Resolve(string name, Node? treeScope) => Resolve(new CounterStyleReference(CounterStyle.NormalizeName(name), treeScope, Predefined: false));

    public CounterStyle Resolve(CounterStyleReference reference)
    {
        if (reference.Predefined || _engine.FindCounterStyle(reference.Name, reference.Scope) is not var (rule, scope))
            return CounterStyle.Predefined.GetValueOrDefault(reference.Name) ?? CounterStyle.Decimal;

        (Node Scope, string Name) key = (scope, reference.Name);
        if (_styles.TryGetValue(key, out var style))
            return style;

        // The rules of the extends chain whose counter style is not created yet, up to a created style, a predefined or
        // unknown style, a rule that does not extend another one, or a cycle. The styles are created from the end of the
        // chain, so a long chain does not recurse once per link (as in Chromium).
        var chain = new List<((Node Scope, string Name) Key, CssCounterStyleRule Rule)>();
        var indices = new Dictionary<(Node Scope, string Name), int>();
        var cycleStart = -1;
        while (true)
        {
            indices.Add(key, chain.Count);
            chain.Add((key, rule));
            if (CounterStyle.GetExtendedReference(rule, key.Scope, predefined: false) is not { } extended || _engine.FindCounterStyle(extended.Name, extended.Scope) is not var (extendedRule, extendedScope))
                break;

            key = (extendedScope, extended.Name);
            if (_styles.ContainsKey(key))
                break;

            if (indices.TryGetValue(key, out var index))
            {
                cycleStart = index;
                break;
            }

            rule = extendedRule;
        }

        // "If one or more @counter-style rules form a cycle with their extends values, all of the counter styles
        // participating in the cycle must be treated as if they were extending the decimal counter style instead"
        var end = chain.Count;
        if (cycleStart >= 0)
        {
            for (var i = cycleStart; i < chain.Count; i++)
            {
                AddStyle(chain[i].Key, chain[i].Rule, static _ => CounterStyle.Decimal);
            }

            end = cycleStart;
        }

        // Each rule extends a style that is already created, or a predefined or unknown style: creating it does not recurse
        for (var i = end - 1; i >= 0; i--)
        {
            AddStyle(chain[i].Key, chain[i].Rule, Resolve);
        }

        return _styles[chain[0].Key];
    }

    private void AddStyle((Node Scope, string Name) key, CssCounterStyleRule rule, Func<CounterStyleReference, CounterStyle> resolveExtended)
    {
        // The rules that do not define a counter style are not collected
        _styles[key] = CounterStyle.Create(rule, key.Scope, predefined: false, resolveExtended) ?? CounterStyle.Decimal;
    }

    /// <summary>
    /// Returns the counter style of a &lt;counter-style&gt; value (https://drafts.csswg.org/css-counter-styles-3/#typedef-counter-style):
    /// a name, or a symbols() function. Returns null when the value is not a counter style (none, a string).
    /// </summary>
    public CounterStyle? Resolve(List<CssComponentValue> value, Node? treeScope)
    {
        return ValueMatcher.TrimWhitespace(value) switch
        {
            [CssPreservedToken { Type: CssTokenType.Ident } name] => Resolve(name.Value, treeScope),
            [CssFunction function] => CounterStyle.Create(function),
            _ => null,
        };
    }

    /// <summary>
    /// Generates the representation of a counter value in a counter style (https://drafts.csswg.org/css-counter-styles-3/#generate-a-counter),
    /// without the prefix and the suffix: when the style cannot represent the value (out of its range, too long...), its
    /// fallback style is used, and the decimal style when the fallback styles loop.
    /// </summary>
    public string Generate(CounterStyle style, long value, WritingMode writingMode, Direction direction)
    {
        // A set, so that a long chain of fallback styles is walked in linear time
        HashSet<CounterStyle>? visited = null;
        while (true)
        {
            if (style.Generate(value, writingMode, direction) is { } representation)
                return representation;

            visited ??= new(ReferenceEqualityComparer.Instance);
            visited.Add(style);
            style = Resolve(style.Fallback);
            if (visited.Contains(style))
                return CounterStyle.Decimal.Generate(value, writingMode, direction)!;
        }
    }

    /// <summary>The marker string of a counter value (https://drafts.csswg.org/css-lists-3/#marker-string): the prefix of the style, the representation of the value, and the suffix of the style, cut after <see cref="GeneratedTextBudget.MaxLength"/> characters.</summary>
    public string GenerateMarker(CounterStyle style, long value, WritingMode writingMode, Direction direction)
    {
        var representation = Generate(style, value, writingMode, direction);
        if (style.Prefix.Length + (long)representation.Length + style.Suffix.Length <= GeneratedTextBudget.MaxLength)
            return style.Prefix + representation + style.Suffix;

        var builder = new StringBuilder();
        _ = GeneratedTextBudget.TryAppend(builder, style.Prefix, GeneratedTextBudget.MaxLength)
            && GeneratedTextBudget.TryAppend(builder, representation, GeneratedTextBudget.MaxLength)
            && GeneratedTextBudget.TryAppend(builder, style.Suffix, GeneratedTextBudget.MaxLength);
        return builder.ToString();
    }
}
