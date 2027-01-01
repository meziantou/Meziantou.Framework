using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml.Schemas;

/// <summary>Provides schema information for tag resolution.</summary>
public interface IYamlSchema
{
    /// <summary>Expands the tag. Example, transforms a short tag '!!str' to its long version 'tag:yaml.org,2002:str'</summary>
    /// <param name="shortTag">The tag.</param>
    /// <returns>Expanded version of the tag.</returns>
    [return: NotNullIfNotNull("shortTag")]
    string? ExpandTag(string shortTag);

    /// <summary>Shortens the tag. Example, transforms a long tag 'tag:yaml.org,2002:str' to its short version '!!str'</summary>
    /// <param name="tag">The tag.</param>
    /// <returns>Expanded version of the tag.</returns>
    [return: NotNullIfNotNull("tag")]
    string? ShortenTag(string tag);

    /// <summary>
    /// Gets the default tag for the specified <see cref="NodeEvent"/>. The default tag can be different from a actual tag of this <see cref="NodeEvent"/>.
    /// </summary>
    /// <param name="nodeEvent">The node event.</param>
    /// <returns>A short tag.</returns>
    string? GetDefaultTag(NodeEvent nodeEvent);

    /// <summary>
    /// Gets the default tag for the specified <see cref="Type"/>. This is only valid for scalar, return null if no default tag found.
    /// </summary>
    /// <returns>A short tag.</returns>
    string? GetDefaultTag(Type type);

    /// <summary>Determines whether the short tag implicit (e.g. !!int).</summary>
    /// <param name="tag">The tag.</param>
    /// <returns><c>true</c> if [is tag implicit] [the specified tag]; otherwise, <c>false</c>.</returns>
    bool IsTagImplicit(string? tag);

    /// <summary>
    /// Gets the default tag and value for the specified <see cref="Scalar" />. The default tag can be different from a actual tag of this <see cref="NodeEvent" />.
    /// </summary>
    /// <param name="scalar">The scalar event.</param>
    /// <param name="decodeValue">if set to <c>true</c> [decode value].</param>
    /// <param name="defaultTag">The default tag decoded from the scalar.</param>
    /// <param name="value">The value extracted from a scalar.</param>
    /// <returns>System.String.</returns>
    bool TryParse(Scalar scalar, bool decodeValue, [NotNullWhen(true)] out string? defaultTag, out object? value);

    /// <summary>Gets the value of the specified <see cref="Scalar" /> as an instance of <paramref name="type"/>.</summary>
    /// <param name="scalar">The scalar event.</param>
    /// <param name="type">The type of the value to get.</param>
    /// <param name="value">The value extracted from the scalar, which is <see langword="null"/> or an instance of <paramref name="type"/>; <see langword="null"/> when the method returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when the schema resolves the scalar to a value of <paramref name="type"/>; <see langword="false"/> when it does not, or when <paramref name="type"/> cannot represent the value, such as an integer out of its range or an impossible date.</returns>
    bool TryParse(Scalar scalar, Type type, out object? value);

    /// <summary>Gets the type for a default tag.</summary>
    /// <param name="tag">The tag in short form.</param>
    /// <returns>The type for a default tag or null if no default tag associated</returns>
    Type? GetTypeForDefaultTag(string? tag);

    /// <summary>Registers a long/short tag association.</summary>
    /// <param name="shortTag">The short tag.</param>
    /// <param name="longTag">The long tag.</param>
    /// <exception cref="ArgumentNullException">
    /// shortTag
    /// or
    /// shortTag
    /// </exception>
    void RegisterTag(string shortTag, string longTag);
}
