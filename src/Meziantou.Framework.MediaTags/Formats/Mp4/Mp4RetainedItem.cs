namespace Meziantou.Framework.MediaTags.Formats.Mp4;

/// <summary>The items of a field that hold more than <see cref="MediaTagInfo"/> can, as stored. They are written back while the field has the value that was read.</summary>
internal sealed class Mp4RetainedItem
{
    public required Mp4Slot Slot { get; init; }

    /// <summary>Gets or sets the value of the field that was read.</summary>
    public string? Value { get; set; }

    /// <summary>Gets or sets the item the value was read from, when writing the value does not give the same item.</summary>
    public byte[]? Item { get; set; }

    /// <summary>Gets the other items of the field.</summary>
    public List<byte[]> OtherItems { get; } = [];
}
