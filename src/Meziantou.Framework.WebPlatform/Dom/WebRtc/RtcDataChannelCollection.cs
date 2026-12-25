using System.Collections;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The data channels of a connection that are not closed, in the order of their creation, and the SCTP stream identifiers
/// they use. The operations do not depend on the number of channels: a page can create 65,535 of them.
/// </summary>
/// <remarks>The collection is used by the event loop of the connection. Only <see cref="IsIdUsed"/> can be called by any thread.</remarks>
internal sealed class RtcDataChannelCollection : IReadOnlyCollection<RtcDataChannel>
{
    private readonly LinkedList<RtcDataChannel> _channels = new();
    private readonly Dictionary<RtcDataChannel, LinkedListNode<RtcDataChannel>> _nodes = new(ReferenceEqualityComparer.Instance);

    // A remote peer can open a channel with the identifier of a channel that is still closing: the channels of an identifier
    // are in the order of their creation
    private readonly Dictionary<ushort, List<RtcDataChannel>> _channelsById = [];
    private readonly RtcStreamIdAllocator _ids = new();
    private readonly Lock _idsLock = new();

    public int Count => _channels.Count;

    public void Add(RtcDataChannel channel)
    {
        _nodes.Add(channel, _channels.AddLast(channel));
        if (channel.Id is { } id)
        {
            AddId(channel, id);
        }
    }

    /// <summary>Removes a closed channel: its identifier can be used again.</summary>
    public void Remove(RtcDataChannel channel)
    {
        if (!_nodes.Remove(channel, out var node))
            return;

        _channels.Remove(node);
        if (channel.Id is { } id && _channelsById.TryGetValue(id, out var channels) && channels.Remove(channel) && channels.Count == 0)
        {
            _channelsById.Remove(id);
            lock (_idsLock)
            {
                _ids.Release(id);
            }
        }
    }

    public void Clear()
    {
        _channels.Clear();
        _nodes.Clear();
        _channelsById.Clear();
        lock (_idsLock)
        {
            _ids.Clear();
        }
    }

    /// <summary>Gives the first free identifier of the DTLS role to a channel of the collection that has none. The channel keeps no identifier when all of them are used.</summary>
    public void AssignId(RtcDataChannel channel, bool isClient)
    {
        if (channel.Id is null && FindFreeId(isClient) is { } id)
        {
            channel.Id = id;
            AddId(channel, id);
        }
    }

    /// <summary>The first free identifier: the DTLS client uses the even ones, and the server the odd ones (https://www.rfc-editor.org/rfc/rfc8832#section-6).</summary>
    public ushort? FindFreeId(bool isClient)
    {
        lock (_idsLock)
        {
            return _ids.FindFree(isClient);
        }
    }

    /// <summary>Whether a channel uses an identifier. Called from any thread.</summary>
    public bool IsIdUsed(ushort id)
    {
        lock (_idsLock)
        {
            return _ids.IsUsed(id);
        }
    }

    /// <summary>The first channel with an identifier, or null.</summary>
    public RtcDataChannel? Find(ushort id) => _channelsById.TryGetValue(id, out var channels) ? channels[0] : null;

    /// <summary>The first open channel with an identifier, or null.</summary>
    public RtcDataChannel? FindOpen(ushort id) => _channelsById.TryGetValue(id, out var channels) ? channels.Find(channel => channel.State is RtcDataChannelState.Open) : null;

    public LinkedList<RtcDataChannel>.Enumerator GetEnumerator() => _channels.GetEnumerator();

    IEnumerator<RtcDataChannel> IEnumerable<RtcDataChannel>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void AddId(RtcDataChannel channel, ushort id)
    {
        if (_channelsById.TryGetValue(id, out var channels))
        {
            channels.Add(channel);
            return;
        }

        _channelsById.Add(id, [channel]);
        lock (_idsLock)
        {
            _ids.Use(id);
        }
    }
}

/// <summary>
/// The SCTP stream identifiers used by the data channels, from 0 to 65534. The first free identifier is found without trying
/// the used ones again: the identifiers below <c>_next</c> are used, except the released ones.
/// </summary>
internal sealed class RtcStreamIdAllocator
{
    private const int MaxId = 65534;

    private readonly HashSet<ushort> _used = [];

    // The state of the even identifiers, then of the odd ones
    private readonly SortedSet<ushort>[] _released = [[], []];
    private readonly int[] _next = [0, 1];

    public bool IsUsed(ushort id) => _used.Contains(id);

    public void Use(ushort id)
    {
        _used.Add(id);
        _released[id & 1].Remove(id);
    }

    public void Release(ushort id)
    {
        if (_used.Remove(id) && id < _next[id & 1])
        {
            _released[id & 1].Add(id);
        }
    }

    public void Clear()
    {
        _used.Clear();
        _released[0].Clear();
        _released[1].Clear();
        (_next[0], _next[1]) = (0, 1);
    }

    /// <summary>Finds the first free identifier, without using it.</summary>
    /// <param name="even">Whether the identifier is even or odd.</param>
    /// <param name="isReserved">Whether an identifier that is not used cannot be chosen, or null.</param>
    public ushort? FindFree(bool even, Predicate<ushort>? isReserved = null)
    {
        var parity = even ? 0 : 1;
        foreach (var id in _released[parity])
        {
            if (isReserved is null || !isReserved(id))
                return id;
        }

        ref var next = ref _next[parity];
        while (next <= MaxId && _used.Contains((ushort)next))
        {
            next += 2;
        }

        for (var id = next; id <= MaxId; id += 2)
        {
            if (!_used.Contains((ushort)id) && (isReserved is null || !isReserved((ushort)id)))
                return (ushort)id;
        }

        return null;
    }
}
