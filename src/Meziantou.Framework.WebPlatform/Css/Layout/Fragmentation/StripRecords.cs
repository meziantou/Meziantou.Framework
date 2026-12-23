using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>What the layout of a box in the strip of a fragmentation context records outside of its fragment (see <see cref="StripRecords"/>).</summary>
internal enum StripRecordKind : byte
{
    /// <summary>The state of a flex or grid container (<see cref="LayoutBox.LayoutState"/>), which gives its lines and its tracks to its fragmentation.</summary>
    LayoutState,

    /// <summary>The position of a float (see <see cref="LayoutContext.FloatPlacements"/>).</summary>
    FloatPlacement,

    /// <summary>The position of a box beside floats (see <see cref="StripRelayout.RecordFloatAvoider"/>).</summary>
    FloatAvoider,

    /// <summary>The position of a collapsed block-end margin (see <see cref="StripRelayout.RecordCollapsedEndMargin"/>).</summary>
    CollapsedEndMargin,
}

/// <summary>
/// The records of the layouts of the boxes of a strip that the fragmentation of the strip reads by box. A box may be laid out several
/// times in the layout of a strip, and its last record is the one that is read: when the layout result cache returns a fragment
/// that is not the one of the last layout of its boxes, their records are made again (see <see cref="Replay"/>).
/// </summary>
/// <remarks>
/// The records of the layout of a box are grouped in one node, which contains the nodes of its descendants: keeping them with each of the
/// nested boxes does not copy them. A node is shared by the nodes of the ancestors whose layouts used the result again: it is in several
/// nodes, and may be several times in one.
/// </remarks>
internal sealed class StripRecords
{
    private readonly List<Record> _records = [];
    private readonly HashSet<Record[]> _replayedNodes = [];
    private readonly HashSet<(ContainerBox Box, StripRecordKind Kind)> _replayedRecords = [];
    private readonly Stack<(Record[] Node, int Index)> _replayStack = [];

    /// <summary>The number of records and nodes: the position where the records of the layout of a box start.</summary>
    public int Count => _records.Count;

    public void Clear() => _records.Clear();

    public void Add(ContainerBox box, StripRecordKind kind, double value) => _records.Add(new Record(box, kind, value, Data: null));

    public void AddLayoutState(ContainerBox box) => _records.Add(new Record(box, StripRecordKind.LayoutState, Value: 0, box.LayoutState));

    /// <summary>Groups the records from a position in a node, and returns it (null when there are none).</summary>
    public Record[]? Group(int start)
    {
        if (start >= _records.Count)
            return null;

        // (a node that only contains another one is the same)
        if (start == _records.Count - 1 && _records[start] is { Box: null, Data: Record[] single })
            return single;

        var node = _records.GetRange(start, _records.Count - start).ToArray();
        _records.RemoveRange(start, _records.Count - start);
        _records.Add(new Record(Box: null, default, Value: 0, node));
        return node;
    }

    /// <summary>Makes the records of a node again.</summary>
    public void Replay(LayoutContext context, Record[] node)
    {
        _records.Add(new Record(Box: null, default, Value: 0, node));

        // The last record of a box is the one that is read: the records are visited from the last one, once for each box. A node already
        // visited has no other last record (the nodes are shared: visiting each occurrence would take an exponential time)
        _replayedNodes.Clear();
        _replayedRecords.Clear();
        _replayStack.Push((node, node.Length - 1));
        while (_replayStack.TryPop(out var current))
        {
            for (var i = current.Index; i >= 0; i--)
            {
                ref readonly var record = ref current.Node[i];
                if (record.Box is { } box)
                {
                    if (_replayedRecords.Add((box, record.Kind)))
                    {
                        Apply(context, box, record);
                    }

                    continue;
                }

                var child = (Record[])record.Data!;
                if (!_replayedNodes.Add(child))
                    continue;

                _replayStack.Push((current.Node, i - 1));
                _replayStack.Push((child, child.Length - 1));
                break;
            }
        }
    }

    private static void Apply(LayoutContext context, ContainerBox box, in Record record)
    {
        switch (record.Kind)
        {
            case StripRecordKind.LayoutState:
                box.LayoutState = record.Data;
                break;
            case StripRecordKind.FloatPlacement:
                context.FloatPlacements[box] = record.Value;
                break;
            case StripRecordKind.FloatAvoider:
                context.StripRelayout?.RecordFloatAvoider(box, record.Value);
                break;
            case StripRecordKind.CollapsedEndMargin:
                context.StripRelayout?.RecordCollapsedEndMargin(box, record.Value);
                break;
        }
    }

    /// <summary>A record, or a node when it has no box: its data are the records of the node.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Record(ContainerBox? Box, StripRecordKind Kind, double Value, object? Data);
}
