using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.WebAudio.Rendering;

/// <summary>An output of a node connected to an input or to a parameter. <paramref name="Order"/> increases with the connections of the context.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct AudioConnection(AudioNode Node, int Output, long Order);

/// <summary>
/// The outputs connected to an input of a node, or to a parameter. The ones of the suspended nodes (see
/// <see cref="AudioNode.IsSuspended"/>) are silent: they are only counted, so that their nodes can be collected.
/// </summary>
internal sealed class AudioConnectionList
{
    private readonly List<AudioConnection> _active = [];
    private bool _hasNewSuspendedNodes;
    private bool _needsSort;

    /// <summary>The connections from the nodes that are rendered, in the order of their creation: the rounding of a sum depends on the order of its terms.</summary>
    public List<AudioConnection> Active
    {
        get
        {
            // Sorted once for all the connections added since the last rendering
            if (_needsSort)
            {
                _needsSort = false;
                _active.Sort(static (left, right) => left.Order.CompareTo(right.Order));
            }

            return _active;
        }
    }

    /// <summary>The number of connections, the ones of the suspended nodes included.</summary>
    public int Count => _active.Count + SuspendedCount;

    private int SuspendedCount { get; set; }

    /// <summary>Adds a new connection, or the one of a node that is not suspended anymore.</summary>
    public void Add(AudioConnection connection)
    {
        _needsSort |= _active.Count > 0 && _active[^1].Order > connection.Order;
        _active.Add(connection);
    }

    public void Remove(AudioConnection connection) => _active.Remove(connection);

    /// <summary>Adds the connection of a suspended node that is rendered again.</summary>
    public void Resume(AudioConnection connection)
    {
        SuspendedCount--;
        Add(connection);
    }

    /// <summary>Called for each connection whose node becomes suspended, before <see cref="RemoveSuspended"/>. Returns whether it is the first one.</summary>
    public bool MarkSuspended()
    {
        var isFirst = !_hasNewSuspendedNodes;
        _hasNewSuspendedNodes = true;
        return isFirst;
    }

    /// <summary>Removes the connections of the suspended nodes from the active ones.</summary>
    public void RemoveSuspended()
    {
        _hasNewSuspendedNodes = false;
        SuspendedCount += _active.RemoveAll(connection => connection.Node.IsSuspended);
    }
}
