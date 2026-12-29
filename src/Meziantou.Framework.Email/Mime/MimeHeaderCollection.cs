using System.Collections;

namespace Meziantou.Framework.Email;

/// <summary>The header fields of a message or of a MIME part, in their order. The names are compared ignoring case.</summary>
public sealed class MimeHeaderCollection : IReadOnlyList<MimeHeader>
{
    private readonly List<MimeHeader> _headers;

    /// <summary>Initializes a new instance of the <see cref="MimeHeaderCollection"/> class with no header.</summary>
    public MimeHeaderCollection()
    {
        _headers = [];
    }

    /// <summary>Initializes a new instance of the <see cref="MimeHeaderCollection"/> class with headers that were read. The collection becomes the owner of the list.</summary>
    internal MimeHeaderCollection(List<MimeHeader> headers)
    {
        _headers = headers;
    }

    /// <summary>Gets a number that changes when the headers do, so that the writer knows whether a message that was read was modified.</summary>
    internal int Version { get; private set; }

    /// <summary>Gets the number of headers.</summary>
    public int Count => _headers.Count;

    /// <summary>Gets a header from its position.</summary>
    /// <param name="index">The position of the header.</param>
    /// <returns>The header.</returns>
    public MimeHeader this[int index] => _headers[index];

    /// <summary>Gets the decoded value of the first header with a name, or <see langword="null"/>.</summary>
    /// <param name="name">The name of the header.</param>
    /// <returns>The value, or <see langword="null"/> when there is no such header.</returns>
    public string? this[string name] => Find(name)?.Value;

    /// <summary>Returns the first header with a name.</summary>
    /// <param name="name">The name of the header.</param>
    /// <returns>The header, or <see langword="null"/>.</returns>
    public MimeHeader? Find(string name) => Find(_headers, name);

    internal static MimeHeader? Find(List<MimeHeader> headers, string name)
    {
        for (var i = 0; i < headers.Count; i++)
        {
            if (headers[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return headers[i];
            }
        }

        return null;
    }

    /// <summary>Returns the headers with a name, in their order.</summary>
    /// <param name="name">The name of the headers.</param>
    /// <returns>The headers.</returns>
    public IEnumerable<MimeHeader> FindAll(string name) => _headers.Where(header => header.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds a header at the end.</summary>
    /// <param name="header">The header.</param>
    public void Add(MimeHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        _headers.Add(header);
        MarkAsChanged();
    }

    /// <summary>Adds a header whose value is a text, encoded when it is not ASCII.</summary>
    /// <param name="name">The name of the header.</param>
    /// <param name="value">The text.</param>
    public void Add(string name, string value) => Add(MimeHeader.Create(name, value));

    /// <summary>Replaces the headers with a name by one header, at the position of the first one, or removes them when the value is <see langword="null"/>.</summary>
    /// <param name="header">The header, or <see langword="null"/> to remove the headers.</param>
    /// <param name="name">The name of the headers to replace.</param>
    public void Set(string name, MimeHeader? header)
    {
        var index = _headers.FindIndex(existing => existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        RemoveAll(name);
        if (header is not null)
        {
            _headers.Insert(index < 0 ? _headers.Count : Math.Min(index, _headers.Count), header);
            MarkAsChanged();
        }
    }

    /// <summary>Replaces the headers with a name by a text value, or removes them when the value is <see langword="null"/>.</summary>
    /// <param name="name">The name of the header.</param>
    /// <param name="value">The text, or <see langword="null"/>.</param>
    public void Set(string name, string? value) => Set(name, value is null ? null : MimeHeader.Create(name, value));

    /// <summary>Replaces the Content-Transfer-Encoding header by a valid one when it has a known encoding with an invalid syntax, before a content is encoded again.</summary>
    internal void NormalizeTransferEncoding()
    {
        if (Find("Content-Transfer-Encoding") is { } header && header.GetValidTransferEncoding() is var validHeader && !ReferenceEquals(header, validHeader))
        {
            Set("Content-Transfer-Encoding", validHeader);
        }
    }

    /// <summary>Removes the headers with a name.</summary>
    /// <param name="name">The name of the headers.</param>
    /// <returns>The number of headers removed.</returns>
    public int RemoveAll(string name)
    {
        var count = _headers.RemoveAll(header => header.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (count > 0)
        {
            MarkAsChanged();
        }

        return count;
    }

    /// <summary>Removes a header.</summary>
    /// <param name="header">The header.</param>
    /// <returns><see langword="true"/> when the collection contained the header.</returns>
    public bool Remove(MimeHeader header)
    {
        if (!_headers.Remove(header))
        {
            return false;
        }

        MarkAsChanged();
        return true;
    }

    /// <summary>Makes the writer format the message again, rather than write the bytes it was read from.</summary>
    internal void MarkAsChanged() => Version++;

    /// <inheritdoc />
    public IEnumerator<MimeHeader> GetEnumerator() => _headers.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
