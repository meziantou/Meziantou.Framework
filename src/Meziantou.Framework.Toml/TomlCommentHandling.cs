namespace Meziantou.Framework.Toml;

/// <summary>
/// Specifies how a <see cref="Utf8TomlReader"/> handles the comments of a document.
/// </summary>
public enum TomlCommentHandling : byte
{
    /// <summary>The comments are validated and skipped.</summary>
    Skip = 0,

    /// <summary>The comments are read as <see cref="Utf8TomlTokenType.Comment"/> tokens.</summary>
    Allow = 1,
}
