using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Schemas;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Nodes;

/// <summary>Represents the Yaml Value.</summary>
public class YamlValue : YamlNode
{
    private Scalar _scalar;

    // The mapping that indexes this key by its text, if any
    private YamlMapping? _indexOwner;

    // A new node is not a change of a model: the setter, which records the changes, is not used
    internal YamlValue(Scalar scalar)
    {
        _scalar = scalar ?? throw new ArgumentNullException(nameof(scalar));
    }

    /// <summary>Initializes a new instance of this type.</summary>
    public YamlValue(object value, IYamlSchema? schema = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        var valueString = ConvertValue(value);
        if (schema == null)
            schema = CoreSchema.Instance;

        Scalar = new Scalar(schema.GetDefaultTag(value.GetType()), valueString);
    }

    private static string ConvertValue(object value)
    {
        if (value is string str)
        {
            return str;
        }

        if (value is bool boolean)
        {
            return boolean ? "true" : "false";
        }

        if (value is char ch)
        {
            return ch.ToString(CultureInfo.InvariantCulture);
        }

        if (value is Enum)
        {
            return value.ToString() ?? string.Empty;
        }

        switch (value)
        {
            case double d:
                return YamlScalar.FormatFloatingPoint(d);
            case float f:
                return YamlScalar.FormatFloatingPoint(f);
            case Half h:
                return YamlScalar.FormatFloatingPoint(h);
        }

        if (value is IFormattable formattable)
        {
            return formattable.ToString(format: null, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return value.ToString() ?? string.Empty;
    }

    /// <summary>Gets or sets the scalar event represented by this YAML value, including source location marks.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public Scalar Scalar
    {
        get { return _scalar; }
        [MemberNotNull(nameof(_scalar))]
        set
        {
            OnChanging();
            ArgumentNullException.ThrowIfNull(value);

            var previous = _scalar;
            _scalar = value;
            if (_indexOwner is not null && !string.Equals(previous?.Value, value.Value, StringComparison.Ordinal))
            {
                _indexOwner.OnKeyTextChanged();
            }
        }
    }

    /// <summary>
    /// Makes <paramref name="mapping"/> the mapping to notify when the text of this key changes. Fails when another mapping
    /// has an index that contains the key.
    /// </summary>
    internal bool TrySetIndexOwner(YamlMapping mapping)
    {
        var owner = Volatile.Read(ref _indexOwner);
        if (ReferenceEquals(owner, mapping))
            return true;

        if (owner is { HasStringIndex: true })
            return false;

        return ReferenceEquals(Interlocked.CompareExchange(ref _indexOwner, mapping, owner), owner);
    }

    /// <summary>Loads data.</summary>
    public static YamlValue Load(EventReader eventReader)
    {
        var scalar = eventReader.Expect<Scalar>();

        return new YamlValue(scalar);
    }

    /// <summary>Creates a deep clone of the current value.</summary>
    public override YamlNode DeepClone()
    {
        return new YamlValue(_scalar);
    }

    /// <summary>Gets anchor.</summary>
    public override string? Anchor
    {
        get { return _scalar.Anchor; }
        set
        {
            Scalar = new Scalar(value,
                _scalar.Tag,
                _scalar.Value,
                _scalar.Style,
                _scalar.IsPlainImplicit,
                _scalar.IsQuotedImplicit,
                _scalar.Start,
                _scalar.End) { IsTagResolved = _scalar.IsTagResolved };
        }
    }

    /// <summary>Gets tag.</summary>
    public override string? Tag
    {
        get { return _scalar.Tag; }
        set
        {
            // An implicit tag is not written, so a specific tag makes the scalar explicit, as it is when parsed.
            // The non-specific tag "!" is written regardless, and removing the tag makes the scalar implicit again.
            var isImplicit = string.IsNullOrEmpty(value) || value == "!";
            Scalar = new Scalar(_scalar.Anchor,
                value,
                _scalar.Value,
                _scalar.Style,
                isImplicit,
                isImplicit,
                _scalar.Start,
                _scalar.End);
        }
    }

    /// <summary>Gets style.</summary>
    public ScalarStyle Style
    {
        get { return _scalar.Style; }
        set
        {
            Scalar = new Scalar(_scalar.Anchor,
                _scalar.Tag,
                _scalar.Value,
                value,
                _scalar.IsPlainImplicit,
                _scalar.IsQuotedImplicit,
                _scalar.Start,
                _scalar.End) { IsTagResolved = _scalar.IsTagResolved };
        }
    }

    /// <summary>Gets a value indicating whether is Canonical.</summary>
    public override bool IsCanonical { get { return _scalar.IsCanonical; } }

    /// <summary>Gets a value indicating whether is Plain Implicit.</summary>
    public bool IsPlainImplicit
    {
        get { return _scalar.IsPlainImplicit; }
        set
        {
            Scalar = new Scalar(_scalar.Anchor,
                _scalar.Tag,
                _scalar.Value,
                _scalar.Style,
                value,
                _scalar.IsQuotedImplicit,
                _scalar.Start,
                _scalar.End) { IsTagResolved = _scalar.IsTagResolved };
        }
    }

    /// <summary>Gets a value indicating whether is Quoted Implicit.</summary>
    public bool IsQuotedImplicit
    {
        get { return _scalar.IsQuotedImplicit; }
        set
        {
            Scalar = new Scalar(_scalar.Anchor,
                _scalar.Tag,
                _scalar.Value,
                _scalar.Style,
                _scalar.IsPlainImplicit,
                value,
                _scalar.Start,
                _scalar.End) { IsTagResolved = _scalar.IsTagResolved };
        }
    }

    /// <summary>Gets value.</summary>
    public string Value
    {
        get { return _scalar.Value; }
        set
        {
            Scalar = new Scalar(_scalar.Anchor,
                _scalar.Tag,
                value,
                _scalar.Style,
                _scalar.IsPlainImplicit,
                _scalar.IsQuotedImplicit,
                _scalar.Start,
                _scalar.End) { IsTagResolved = _scalar.IsTagResolved };
        }
    }
}
