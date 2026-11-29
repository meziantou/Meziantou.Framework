namespace Meziantou.Framework.Yaml.Serialization;

/// <summary>
/// A mapping key that is written again and again, such as the name of a member, analyzed once: like
/// <c>JsonEncodedText</c> in System.Text.Json, create it once and give it to <see cref="YamlWriter.WritePropertyName(YamlEncodedName)"/>
/// or <see cref="YamlWriter.WriteString(YamlEncodedName, string?)"/>.
/// </summary>
/// <remarks>
/// The writer writes the key the way <see cref="YamlWriter.WritePropertyName(string)"/> writes <see cref="Name"/>, and
/// skips the analysis of the key when the name is known to be written plain.
/// </remarks>
public sealed class YamlEncodedName
{
    /// <summary>Initializes a new instance of the <see cref="YamlEncodedName"/> class.</summary>
    /// <param name="name">The key.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public YamlEncodedName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        IsPlainBlockKey = YamlWriter.IsUnambiguousPlainBlockKeyText(name);
    }

    /// <summary>Gets the key.</summary>
    public string Name { get; }

    /// <summary>
    /// Gets a value indicating whether the key is written plain in a block mapping, whatever its position, when the options
    /// of the writer prefer the plain style and the schema is not the JSON one.
    /// </summary>
    internal bool IsPlainBlockKey { get; }

    /// <inheritdoc/>
    public override string ToString() => Name;
}
