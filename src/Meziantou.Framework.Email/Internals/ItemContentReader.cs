using Meziantou.Framework.Email.Mapi;
using Meziantou.Framework.Email.Storage;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Reads the contents of an item that are loaded in memory, the ones of its embedded messages included, and limits their total size. The attachments that refer to the same data of the file share their content.</summary>
internal sealed class ItemContentReader(PstReadOptions options)
{
    private readonly Dictionary<object, byte[]> _contents = [];
    private long _size;

    /// <summary>Returns the content of an attachment. The array must not be modified: the attachments that have the same content share it.</summary>
    public byte[] GetContent(MapiAttachment attachment)
    {
        if (attachment.ContentProperty is not { } property)
        {
            return [];
        }

        // The size is checked before the content is loaded
        Add(property.GetSize());
        if (property.Source.GetContentKey(property.Raw) is not { } key)
        {
            return property.GetBytes();
        }

        if (!_contents.TryGetValue(key, out var content))
        {
            content = property.GetBytes();
            _contents.Add(key, content);
        }

        return content;
    }

    /// <summary>Counts the text of a body.</summary>
    public string? Add(string? text)
    {
        Add((text?.Length ?? 0) * 2L);
        return text;
    }

    private void Add(long size)
    {
        _size += size;
        if (_size > options.MaxItemContentSize)
        {
            throw new EmailResourceLimitException($"The bodies and the attachments of the item are larger than the limit of {options.MaxItemContentSize} bytes.");
        }
    }
}
