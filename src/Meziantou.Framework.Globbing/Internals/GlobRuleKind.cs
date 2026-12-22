namespace Meziantou.Framework.Globbing.Internals;

/// <summary>What the last segment of a path must be for a pattern to match it.</summary>
internal enum GlobRuleKind
{
    /// <summary>The last segment of the path does not tell whether the pattern can match it.</summary>
    Other,

    /// <summary>One of a few names, such as <c>node_modules</c> or <c>[Bb]in</c>.</summary>
    Name,

    /// <summary>A name with one of a few extensions, such as <c>*.log</c> or <c>*.[Cc]ache</c>.</summary>
    Extension,

    /// <summary>A name that starts with one of a few characters, such as <c>_ReSharper*</c>.</summary>
    FirstCharacter,
}
