namespace Meziantou.Framework.MediaTags.Formats.Asf;

/// <summary>A property or custom field the file has several attributes for.</summary>
/// <param name="Written">The attribute the writer writes for the value that was read. The other ones are kept while it is the same.</param>
/// <param name="Others">The other attributes read into the same property or custom field. Their name can be another one the property is read from, such as Date for WM/Year.</param>
internal sealed record AsfRepeatedAttribute(AsfAttribute Written, List<AsfAttribute> Others)
{
    /// <summary>Gets whether an attribute to write is the one of the value that was read.</summary>
    public bool IsUnchanged(AsfAttribute attribute)
        => string.Equals(attribute.Name, Written.Name, StringComparison.OrdinalIgnoreCase)
            && attribute.Type == Written.Type
            && attribute.Value.Span.SequenceEqual(Written.Value.Span);
}
