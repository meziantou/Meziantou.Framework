namespace Meziantou.Framework.Toml;

/// <summary>
/// Specifies how an integer is written.
/// </summary>
#pragma warning disable CA1720 // The members are named after the bases of the integers
public enum TomlIntegerFormat
{
    /// <summary>In decimal, such as <c>255</c>.</summary>
    Decimal = 0,

    /// <summary>In hexadecimal, such as <c>0xff</c>. A negative value is written in decimal.</summary>
    Hexadecimal = 1,

    /// <summary>In octal, such as <c>0o377</c>. A negative value is written in decimal.</summary>
    Octal = 2,

    /// <summary>In binary, such as <c>0b11111111</c>. A negative value is written in decimal.</summary>
    Binary = 3,
}
#pragma warning restore CA1720
