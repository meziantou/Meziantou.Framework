using System.Diagnostics;
using System.Runtime.InteropServices;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

/// <summary>
/// A key and its value in a table of a <see cref="TomlDocument"/>.
/// </summary>
[DebuggerDisplay("{Name,nq} = {Value}")]
[StructLayout(LayoutKind.Auto)]
public readonly struct TomlProperty
{
    internal TomlProperty(TomlElement value)
    {
        Value = value;
    }

    /// <summary>Gets the value.</summary>
    public TomlElement Value { get; }

    /// <summary>Gets the decoded key.</summary>
    public string Name
    {
        get
        {
            ref var row = ref Value.Document.GetRow(Value.RowIndex);
            return Utf8TomlStringDecoder.GetString(Value.Document.GetKeySpan(row), row.KeyFlags);
        }
    }

    /// <summary>Gets how the key is written: bare, or quoted.</summary>
    public Utf8TomlTokenFlags NameFlags => Value.Document.GetRow(Value.RowIndex).KeyFlags & (Utf8TomlTokenFlags.Basic | Utf8TomlTokenFlags.Literal | Utf8TomlTokenFlags.RawValue);

    internal ReadOnlySpan<byte> RawName => Value.Document.GetKeySpan(Value.Document.GetRow(Value.RowIndex));

    /// <summary>Compares the key to UTF-8 text, without allocating.</summary>
    public bool NameEquals(ReadOnlySpan<byte> utf8Text)
    {
        ref var row = ref Value.Document.GetRow(Value.RowIndex);
        return Utf8TomlStringDecoder.ValueEquals(Value.Document.GetKeySpan(row), row.KeyFlags, utf8Text);
    }

    /// <summary>Compares the key to text, without allocating.</summary>
    public bool NameEquals(ReadOnlySpan<char> text)
    {
        ref var row = ref Value.Document.GetRow(Value.RowIndex);
        return Utf8TomlStringDecoder.ValueEquals(Value.Document.GetKeySpan(row), row.KeyFlags, text);
    }

    /// <summary>Compares the key to text, without allocating.</summary>
    public bool NameEquals(string? text) => text is not null && NameEquals(text.AsSpan());

    /// <inheritdoc />
    public override string ToString() => $"{Name} = {Value}";
}
