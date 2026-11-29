namespace Meziantou.Framework.Toml;

/// <summary>
/// Describes how the current token of a <see cref="Utf8TomlReader"/> is written.
/// </summary>
[Flags]
#pragma warning disable CA1069 // The integer bases share no bit with the string styles, but they apply to different tokens
public enum Utf8TomlTokenFlags : ushort
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>The key segment is the last one of its key.</summary>
    LastKeySegment = 1 << 0,

    /// <summary>The key segment belongs to a table or an array-of-tables header.</summary>
    HeaderKey = 1 << 1,

    /// <summary>The string or key is a basic string, written between double quotes.</summary>
    Basic = 1 << 2,

    /// <summary>The string or key is a literal string, written between single quotes.</summary>
    Literal = 1 << 3,

    /// <summary>The string is a multi-line string.</summary>
    Multiline = 1 << 4,

    /// <summary>The bytes of <see cref="Utf8TomlReader.ValueSpan"/> are the value: there is no escape sequence to decode.</summary>
    RawValue = 1 << 5,

    /// <summary>The integer is written in hexadecimal (<c>0x</c>).</summary>
    Hexadecimal = 1 << 6,

    /// <summary>The integer is written in octal (<c>0o</c>).</summary>
    Octal = 1 << 7,

    /// <summary>The integer is written in binary (<c>0b</c>).</summary>
    Binary = 1 << 8,

    /// <summary>The number contains underscores between its digits.</summary>
    HasUnderscores = 1 << 9,

    /// <summary>The float is <c>inf</c> or <c>nan</c>, with an optional sign.</summary>
    SpecialFloat = 1 << 10,

    /// <summary>The offset date-time uses the <c>Z</c> offset.</summary>
    UtcOffset = 1 << 11,

    /// <summary>The comment follows a value or a header on the same line.</summary>
    TrailingComment = 1 << 12,
}
#pragma warning restore CA1069
