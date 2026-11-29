namespace Meziantou.Framework.Toml.Serialization;

/// <summary>
/// The kind of a <see cref="TomlTriviaMetadata"/>.
/// </summary>
public enum TomlTriviaKind
{
    /// <summary>Spaces and tabs.</summary>
    Whitespaces,

    /// <summary>A new line.</summary>
    NewLine,

    /// <summary>A comment, including its <c>#</c>.</summary>
    Comment,
}
