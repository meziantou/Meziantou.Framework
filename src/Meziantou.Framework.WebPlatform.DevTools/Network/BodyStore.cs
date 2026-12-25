using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.Framework.WebPlatform.DevTools.Network;

/// <summary>The body of a response, shared with the page: its decoded content, or its bytes when it has none.</summary>
internal readonly record struct ResponseBody(string? Content, ReadOnlyMemory<byte> Bytes)
{
    /// <summary>Returns the number of bytes of the body.</summary>
    public int GetLength() => Content is null ? Bytes.Length : Encoding.UTF8.GetByteCount(Content);
}

/// <summary>The bodies of a request and of its response.</summary>
internal sealed record StoredBody(ResponseBody Body, ReadOnlyMemory<byte>? PostData, long Length);

/// <summary>The last bodies of the requests of a page: the oldest ones are removed when their total size exceeds a limit.</summary>
internal sealed class BodyStore(long maxSize)
{
    /// <summary>The memory of an entry in addition to its bodies (approximate): it limits the number of the empty bodies.</summary>
    internal const long EntrySize = 512;

    private readonly Dictionary<string, LinkedListNode<(string RequestId, StoredBody Body)>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<(string RequestId, StoredBody Body)> _order = [];
    private long _size;

    public int Count => _entries.Count;

    public bool TryGetValue(string requestId, [NotNullWhen(true)] out StoredBody? body)
    {
        body = _entries.TryGetValue(requestId, out var node) ? node.Value.Body : null;
        return body is not null;
    }

    /// <summary>Adds the bodies of a request. A body that is larger than the limit is not kept, and does not remove the other ones.</summary>
    public void Add(string requestId, StoredBody body)
    {
        if (_entries.TryGetValue(requestId, out var existing))
        {
            Remove(existing);
        }

        var size = body.Length + EntrySize;
        if (size > maxSize)
            return;

        while (_size + size > maxSize && _order.First is { } oldest)
        {
            Remove(oldest);
        }

        _entries.Add(requestId, _order.AddLast((requestId, body)));
        _size += size;
    }

    private void Remove(LinkedListNode<(string RequestId, StoredBody Body)> node)
    {
        _order.Remove(node);
        _entries.Remove(node.Value.RequestId);
        _size -= node.Value.Body.Length + EntrySize;
    }
}
