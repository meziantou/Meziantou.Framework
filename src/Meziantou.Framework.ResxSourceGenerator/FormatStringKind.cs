namespace Meziantou.Framework.ResxSourceGenerator;

internal enum FormatStringKind
{
    Valid,

    /// <summary>The text has braces, but no placeholder.</summary>
    NotAFormat,

    /// <summary>The text has a placeholder, but <c>string.Format</c> cannot parse it.</summary>
    InvalidFormat,

    TooManyArguments,
}
