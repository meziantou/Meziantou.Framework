namespace Meziantou.Framework.Toml.Serialization;

/// <summary>
/// The text around a key, such as a comment, that a <see cref="TomlMetadataStore"/> keeps to write it back.
/// </summary>
/// <param name="Kind">The kind of the text.</param>
/// <param name="Text">The text.</param>
public record struct TomlTriviaMetadata(TomlTriviaKind Kind, string? Text);
