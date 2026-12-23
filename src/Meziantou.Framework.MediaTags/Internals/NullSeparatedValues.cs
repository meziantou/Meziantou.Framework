namespace Meziantou.Framework.MediaTags.Internals;

/// <summary>
/// Reads and writes the texts that hold several values separated by a null character, as ID3v2.4 frames and APEv2 items do.
/// </summary>
/// <remarks>
/// The properties and the custom fields hold the first value. The whole text is kept in <see cref="MediaTagInfo.NullSeparatedTexts"/>
/// and written again as long as the caller does not change the first value. The other formats only store the first value.
/// </remarks>
internal static class NullSeparatedValues
{
    /// <summary>Gets the first value that is not empty, or an empty string when there is none.</summary>
    public static string GetFirst(string text)
    {
        if (!text.Contains('\0', StringComparison.Ordinal))
            return text;

        foreach (var range in text.AsSpan().Split('\0'))
        {
            var value = text.AsSpan(range);
            if (!value.IsEmpty)
                return value.ToString();
        }

        return "";
    }

    /// <summary>Gets the name of the text a custom field is read from, which cannot be the name of a property.</summary>
    public static string GetCustomFieldName(string key) => "custom:" + key;

    /// <summary>Gets the value of a property from a text, and keeps the other values of the text.</summary>
    /// <param name="tags">The tags the property belongs to.</param>
    /// <param name="name">The name of the property, or the one <see cref="GetCustomFieldName"/> returns.</param>
    /// <param name="current">The value of the property. A value already read is kept, and a text that starts with it completes it.</param>
    /// <param name="text">The text.</param>
    public static string Read(MediaTagInfo tags, string name, string? current, string text)
    {
        var first = GetFirst(text);
        if (text.Length != first.Length && (current is null || current == first))
        {
            tags.NullSeparatedTexts ??= new(StringComparer.OrdinalIgnoreCase);
            _ = tags.NullSeparatedTexts.TryAdd(name, text);
        }

        return current ?? first;
    }

    /// <summary>Gets the text to write for a value: all the values that were read when it is still the first one.</summary>
    [return: NotNullIfNotNull(nameof(value))]
    public static string? Format(MediaTagInfo tags, string name, string? value)
    {
        if (value is not null && tags.NullSeparatedTexts is { } texts && texts.TryGetValue(name, out var text) && GetFirst(text) == value)
            return text;

        return value;
    }
}
