using System.Text;

namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>
/// Concatenates strings, keeping a single string as it is: a <see cref="StringBuilder"/> is only created when a second
/// string is appended.
/// </summary>
internal struct StringAccumulator
{
    private string? _value;
    private StringBuilder? _builder;
    private bool _usesBuilder;

    public readonly bool IsEmpty => !_usesBuilder && _value is null;

    /// <summary>Gets a value indicating whether the concatenated value ends with <paramref name="value"/>.</summary>
    public readonly bool EndsWith(char value) => _usesBuilder ? _builder![^1] == value : _value is { Length: > 0 } s && s[^1] == value;

    /// <summary>Gets a value indicating whether the concatenated value ends with <paramref name="value"/>.</summary>
    public readonly bool EndsWith(string value)
    {
        if (!_usesBuilder)
            return _value is not null && _value.EndsWith(value, StringComparison.Ordinal);

        var builder = _builder!;
        if (builder.Length < value.Length)
            return false;

        var offset = builder.Length - value.Length;
        for (var i = 0; i < value.Length; i++)
        {
            if (builder[offset + i] != value[i])
                return false;
        }

        return true;
    }

    public void Append(string value)
    {
        if (value.Length == 0)
            return;

        if (_usesBuilder)
        {
            _builder!.Append(value);
        }
        else if (_value is null)
        {
            _value = value;
        }
        else
        {
            _builder ??= new StringBuilder();
            _builder.Append(_value).Append(value);
            _value = null;
            _usesBuilder = true;
        }
    }

    /// <summary>Returns the concatenated value, and starts again from an empty value.</summary>
    public string ToStringAndClear()
    {
        string result;
        if (_usesBuilder)
        {
            result = _builder!.ToString();
            _builder.Clear();
            _usesBuilder = false;
        }
        else
        {
            result = _value ?? "";
            _value = null;
        }

        return result;
    }

    /// <summary>Returns the concatenated value without its trailing whitespace, as <see cref="string.TrimEnd()"/> removes it.</summary>
    public readonly string ToStringTrimEnd()
    {
        if (!_usesBuilder)
            return (_value ?? "").TrimEnd();

        var builder = _builder!;
        var length = builder.Length;
        while (length > 0 && char.IsWhiteSpace(builder[length - 1]))
        {
            length--;
        }

        return builder.ToString(0, length);
    }
}
