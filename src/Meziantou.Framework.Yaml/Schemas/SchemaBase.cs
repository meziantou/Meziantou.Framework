using System.Text.RegularExpressions;
using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml.Schemas;

/// <summary>Base implementation for a based schema.</summary>
public abstract class SchemaBase : IYamlSchema
{
    private readonly Lock _lock = new Lock();

    private readonly Dictionary<string, string> _shortTagToLongTag = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _longTagToShortTag = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly List<ScalarResolutionRule> _scalarTagResolutionRules = new List<ScalarResolutionRule>();

    private readonly Dictionary<Type, string> _mapTypeToShortTag = new Dictionary<Type, string>();
    private readonly Dictionary<string, Type> _mapShortTagToType = new Dictionary<string, Type>(StringComparer.Ordinal);

    private bool _needFirstUpdate = true;

    // The rules that resolve the scalars, which are never modified once published: reading them takes no lock. The lock is
    // only taken to create them, the first time and after a rule is added.
    private volatile ScalarRuleSet? _scalarRules;

    /// <summary>
    /// The string short tag: !!str
    /// </summary>
    public const string StrShortTag = "!!str";

    /// <summary>
    /// The string long tag: tag:yaml.org,2002:str
    /// </summary>
    public const string StrLongTag = "tag:yaml.org,2002:str";

    /// <summary>Expands a short tag into its long form.</summary>
    [return: NotNullIfNotNull("shortTag")]
    public string? ExpandTag(string? shortTag)
    {
        if (shortTag == null)
            return null;

        return _shortTagToLongTag.TryGetValue(shortTag, out var tagExpanded) ? tagExpanded : shortTag;
    }

    /// <summary>Converts a long tag into its short form.</summary>
    [return: NotNullIfNotNull(nameof(tag))]
    public string? ShortenTag(string? tag)
    {
        if (tag is null)
            return null;

        return _longTagToShortTag.TryGetValue(tag, out var tagShortened) ? tagShortened : tag;
    }

    /// <summary>Gets default Tag.</summary>
    public string? GetDefaultTag(NodeEvent nodeEvent)
    {
        GetScalarRules();

        ArgumentNullException.ThrowIfNull(nodeEvent);

        if (nodeEvent is MappingStart mapping)
        {
            return GetDefaultTag(mapping);
        }

        if (nodeEvent is SequenceStart sequence)
        {
            return GetDefaultTag(sequence);
        }

        if (nodeEvent is Scalar scalar)
        {
            _ = TryParse(scalar, decodeValue: false, out var tag, out _);
            return tag;
        }

        throw new NotSupportedException($"NodeEvent [{nodeEvent.GetType().FullName}] not supported");
    }

    /// <summary>Gets default Tag.</summary>
    public string? GetDefaultTag(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        GetScalarRules();

        _mapTypeToShortTag.TryGetValue(type, out var defaultTag);
        return defaultTag;
    }

    /// <summary>Determines whether tag Implicit.</summary>
    public bool IsTagImplicit(string? tag)
    {
        if (tag == null)
        {
            return true;
        }
        return _shortTagToLongTag.ContainsKey(tag);
    }

    /// <summary>Registers a long/short tag association.</summary>
    /// <param name="shortTag">The short tag.</param>
    /// <param name="longTag">The long tag.</param>
    /// <exception cref="ArgumentNullException">
    /// shortTag
    /// or
    /// shortTag
    /// </exception>
    public void RegisterTag(string shortTag, string longTag)
    {
        ArgumentNullException.ThrowIfNull(shortTag);
        ArgumentNullException.ThrowIfNull(longTag);

        _shortTagToLongTag[shortTag] = longTag;
        _longTagToShortTag[longTag] = shortTag;
    }

    /// <summary>
    /// Gets the default tag for a <see cref="MappingStart"/> event.
    /// </summary>
    /// <param name="nodeEvent">The node event.</param>
    /// <returns>The default tag for a map.</returns>
    protected abstract string GetDefaultTag(MappingStart nodeEvent);

    /// <summary>
    /// Gets the default tag for a <see cref="SequenceStart"/> event.
    /// </summary>
    /// <param name="nodeEvent">The node event.</param>
    /// <returns>The default tag for a seq.</returns>
    protected abstract string GetDefaultTag(SequenceStart nodeEvent);

    /// <summary>Tries to parse.</summary>
    public virtual bool TryParse(Scalar scalar, bool decodeValue, [NotNullWhen(true)] out string? defaultTag, out object? value)
    {
        ArgumentNullException.ThrowIfNull(scalar);

        var scalarRules = GetScalarRules();

        defaultTag = null;
        value = null;

        // Implicit tag resolution only applies to plain scalars: an untagged quoted, literal, or folded scalar is a string.
        if (!IsPlainStyle(scalar.Style))
        {
            defaultTag = StrShortTag;
            if (decodeValue)
            {
                value = scalar.Value;
            }
            return true;
        }

        // Parse only values if we have some rules
        if (scalarRules.Rules.Length > 0)
        {
            foreach (var rule in scalarRules.Rules)
            {
                var match = rule.Pattern.Match(scalar.Value);
                if (!match.Success)
                    continue;

                defaultTag = rule.Tag;
                if (decodeValue)
                {
                    value = rule.Decode(match);
                }
                return true;
            }
        }
        else
        {
            // Expand the tag to a default tag.
            defaultTag = ShortenTag(scalar.Tag);
        }

        // Value was not successfully decoded
        return false;
    }

    /// <inheritdoc/>
    public bool TryParse(Scalar scalar, Type type, out object? value)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        ArgumentNullException.ThrowIfNull(type);

        var scalarRules = GetScalarRules();

        value = null;

        // Implicit tag resolution only applies to plain scalars: an untagged quoted, literal, or folded scalar is a string.
        if (!IsPlainStyle(scalar.Style))
        {
            if (type != typeof(string))
            {
                return false;
            }

            value = scalar.Value;
            return true;
        }

        // Parse only values if we have some rules
        if (scalarRules.RulesByType.TryGetValue(type, out var rules))
        {
            foreach (var rule in rules)
            {
                var match = rule.Pattern.Match(scalar.Value);
                if (match.Success && TryConvertDecodedValue(rule.Decode(match), type, out value))
                {
                    return true;
                }
            }
        }

        // Value was not successfully decoded
        return false;
    }

    // A rule matches the spelling of a scalar, so what it decodes can have another type than the requested one: an integer
    // has the narrowest type that can represent it, and an impossible date is a string
    private static bool TryConvertDecodedValue(object? decodedValue, Type type, out object? value)
    {
        if (decodedValue is null || type.IsInstanceOfType(decodedValue))
        {
            value = decodedValue;
            return true;
        }

        Int128? integer = decodedValue switch
        {
            sbyte number => number,
            byte number => number,
            short number => number,
            ushort number => number,
            int number => number,
            uint number => number,
            long number => number,
            ulong number => number,
            _ => null,
        };

        value = null;
        if (type == typeof(int) && integer >= int.MinValue && integer <= int.MaxValue)
        {
            value = (int)integer.GetValueOrDefault();
        }
        else if (type == typeof(long) && integer >= long.MinValue && integer <= long.MaxValue)
        {
            value = (long)integer.GetValueOrDefault();
        }
        else if (type == typeof(ulong) && integer >= ulong.MinValue && integer <= ulong.MaxValue)
        {
            value = (ulong)integer.GetValueOrDefault();
        }

        return value is not null;
    }

    /// <summary>Gets type For Default Tag.</summary>
    public Type? GetTypeForDefaultTag(string? tag)
    {
        if (tag == null)
        {
            return null;
        }

        _mapShortTagToType.TryGetValue(tag, out var type);
        return type;
    }

    /// <summary>Prepare scalar rules. In the implementation of this method, should call</summary>
    protected virtual void PrepareScalarRules()
    {
    }

    private static bool IsPlainStyle(ScalarStyle style) => style is ScalarStyle.Any or ScalarStyle.Plain;

    /// <summary>
    /// Add a tag resolution rule that is invoked when <paramref name="regex" /> matches
    /// the <see cref="Scalar">Value of</see> a <see cref="Scalar" /> node.
    /// The tag is resolved to <paramref name="tag" /> and <paramref name="decode" /> is
    /// invoked when actual value of type <typeparamref name="T" /> is extracted from
    /// the node text.
    /// </summary>
    /// <typeparam name="T">Type of the scalar</typeparam>
    /// <param name="tag">The tag.</param>
    /// <param name="regex">The regex.</param>
    /// <param name="decode">The decode function.</param>
    /// <param name="encode">The encode function.</param>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Yaml.Tests/SchemaTests.cs" ref:region="SchemaBase_AddScalarRule" ref:dedent="true">
    /// private sealed class OnOffSchema : CoreSchema
    /// {
    ///     protected override void PrepareScalarRules()
    ///     {
    ///         base.PrepareScalarRules();
    ///
    ///         // Resolve on/off as booleans, in addition to the rules of the core schema
    ///         AddScalarRule("!!bool", "on|On|ON", _ =&gt; true, null);
    ///         AddScalarRule("!!bool", "off|Off|OFF", _ =&gt; false, null);
    ///     }
    /// }
    /// </code>
    /// </example>
    protected void AddScalarRule<T>(string tag, [StringSyntax(StringSyntaxAttribute.Regex)] string regex, Func<Match, T?> decode, Func<T, string>? encode)
    {
        // Make sure the tag is expanded to its long form
        var longTag = ShortenTag(tag);
        AddScalarRule(new ScalarResolutionRule(longTag, regex, m => decode(m), encode is null ? null : m => encode((T)m), typeof(T)));
    }

    /// <summary>Adds a scalar resolution rule for one or more CLR types.</summary>
    protected void AddScalarRule(Type[] types, string tag, [StringSyntax(StringSyntaxAttribute.Regex)] string regex, Func<Match, object?> decode, Func<object, string>? encode)
    {
        // Make sure the tag is expanded to its long form
        var longTag = ShortenTag(tag);
        AddScalarRule(new ScalarResolutionRule(longTag, regex, decode, encode, types));
    }

    private void AddScalarRule(ScalarResolutionRule rule)
    {
        lock (_lock)
        {
            _scalarTagResolutionRules.Add(rule);
            _scalarRules = null;
        }
    }

    /// <summary>Registers a default tag mapping for <typeparamref name="T"/>.</summary>
    protected void RegisterDefaultTagMapping<T>(string tag, bool isDefault = false)
    {
        ArgumentNullException.ThrowIfNull(tag);
        RegisterDefaultTagMapping(tag, typeof(T), isDefault);
    }

    /// <summary>Registers a default tag mapping for the specified CLR type.</summary>
    protected void RegisterDefaultTagMapping(string tag, Type type, bool isDefault)
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(type);

        _mapTypeToShortTag.TryAdd(type, tag);
        if (isDefault)
        {
            _mapShortTagToType[tag] = type;
        }
    }

    private ScalarRuleSet GetScalarRules() => _scalarRules ?? CreateScalarRules();

    private ScalarRuleSet CreateScalarRules()
    {
        lock (_lock)
        {
            // Another thread can have created the rules in the meantime
            if (_scalarRules is { } existing)
                return existing;

            if (_needFirstUpdate)
            {
                PrepareScalarRules();
                _needFirstUpdate = false;
            }

            var rulesByType = new Dictionary<Type, List<ScalarResolutionRule>>();
            foreach (var rule in _scalarTagResolutionRules)
            {
                foreach (var type in rule.GetTypeOfValue())
                {
                    if (!rulesByType.TryGetValue(type, out var rules))
                    {
                        rules = [];
                        rulesByType.Add(type, rules);
                    }

                    rules.Add(rule);
                }
            }

            var result = new ScalarRuleSet([.. _scalarTagResolutionRules], rulesByType);
            _scalarRules = result;
            return result;
        }
    }

    private sealed record ScalarRuleSet(ScalarResolutionRule[] Rules, Dictionary<Type, List<ScalarResolutionRule>> RulesByType);

    private class ScalarResolutionRule
    {
        public ScalarResolutionRule(string shortTag, [StringSyntax(StringSyntaxAttribute.Regex)] string regex, Func<Match, object?> decoder, Func<object, string>? encoder, params Type[] types)
        {
            Tag = shortTag;
            Pattern = new Regex(@"\A(?:" + regex + @")\z", RegexOptions.None, Timeout.InfiniteTimeSpan);
            this._types = types;
            _decoder = decoder;
            _encoder = encoder;
        }

        private readonly Type[] _types;
        private readonly Func<Match, object?> _decoder;
        private readonly Func<object, string>? _encoder;

        public string Tag { get; protected set; }
        public Regex Pattern { get; protected set; }

        public object? Decode(Match m)
        {
            return _decoder(m);
        }

        public string Encode(object obj)
        {
            if (_encoder is null)
            {
                throw new InvalidOperationException("This scalar resolution rule does not define an encoder.");
            }

            return _encoder(obj);
        }

        public Type[] GetTypeOfValue()
        {
            return _types;
        }

        public bool HasEncoder()
        {
            return _encoder != null;
        }

        public bool IsMatch(string value)
        {
            return Pattern.IsMatch(value);
        }
    }
}
