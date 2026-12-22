using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The absolutely positioned boxes that wait for the layout of their containing block, in tree order (see
/// <see cref="BoxFragment.PendingOutOfFlow"/>). Each ancestor of the boxes moves the lists of its children to its own one, with
/// their offsets: a long list is added as a whole, so carrying the boxes up to a containing block does not take a time and a
/// memory quadratic in the depth of the tree. A list is used once: the candidates and the lists added to another list belong to it.
/// </summary>
internal sealed class PendingOutOfFlowList
{
    /// <summary>The number of candidates of the lists whose candidates are moved one by one to the list of the parent.</summary>
    private const int MaxMovedCandidates = 16;

    /// <summary>
    /// The number of offsets added one by one to the static position of a candidate, from the innermost: the order of the additions, so
    /// the rounding of the result, is the one of the ancestors. The offsets above them are added at once.
    /// </summary>
    private const int MaxAddedOffsets = 128;

    private readonly List<PendingOutOfFlowItem> _items = [];

    // The boxes that lay out the candidates. The candidates of a list wait for ancestors of the same box: the nearest containing block of
    // its absolutely positioned descendants and the one of its fixed positioned descendants, so there are rarely more than two of them
    private ContainerBox? _host;
    private ContainerBox? _otherHost;
    private bool _hasMoreHosts;

    /// <summary>Whether the list has no candidates.</summary>
    public bool IsEmpty => _items.Count == 0;

    /// <summary>Whether some of the items are lists.</summary>
    private bool _hasLists;

    /// <summary>Adds a candidate, whose static position is in the coordinates of the fragment that has the list.</summary>
    public void Add(OutOfFlowCandidate candidate)
    {
        AddHost(candidate.Host);
        _items.Add(new PendingOutOfFlowItem(candidate, List: null, PhysicalOffset.Zero));
    }

    /// <summary>Adds the candidates of another list, whose static positions are translated by <paramref name="offset"/>.</summary>
    public void Add(PendingOutOfFlowList list, PhysicalOffset offset)
    {
        if (list.IsEmpty)
            return;

        if (!list._hasLists && list._items.Count <= MaxMovedCandidates)
        {
            foreach (var item in list._items)
            {
                item.Candidate!.StaticPosition += offset;
                Add(item.Candidate);
            }

            return;
        }

        AddHost(list._host);
        AddHost(list._otherHost);
        _hasMoreHosts |= list._hasMoreHosts;
        _hasLists = true;
        _items.Add(new PendingOutOfFlowItem(Candidate: null, list, offset));
    }

    private void AddHost(ContainerBox? host)
    {
        if (host is null || ReferenceEquals(_host, host) || ReferenceEquals(_otherHost, host))
            return;

        if (_host is null)
        {
            _host = host;
        }
        else if (_otherHost is null)
        {
            _otherHost = host;
        }
        else
        {
            _hasMoreHosts = true;
        }
    }

    /// <summary>Whether a box may lay out some of the candidates.</summary>
    private bool MayHaveHost(ContainerBox host) => _hasMoreHosts || ReferenceEquals(_host, host) || ReferenceEquals(_otherHost, host);

    /// <summary>Translates the static positions of the candidates.</summary>
    public void Translate(PhysicalOffset offset)
    {
        if (!_hasLists)
        {
            foreach (var item in _items)
            {
                item.Candidate!.StaticPosition += offset;
            }

            return;
        }

        var list = new PendingOutOfFlowList { _host = _host, _otherHost = _otherHost, _hasMoreHosts = _hasMoreHosts, _hasLists = true };
        list._items.AddRange(_items);
        _items.Clear();
        _items.Add(new PendingOutOfFlowItem(Candidate: null, list, offset));
    }

    /// <summary>Returns all the candidates, in tree order.</summary>
    public List<OutOfFlowCandidate> ToCandidates()
    {
        var items = new List<PendingOutOfFlowItem>();
        CopyItems(host: null, items);
        var result = new List<OutOfFlowCandidate>(items.Count);
        foreach (var item in items)
        {
            result.Add(item.Candidate!);
        }

        return result;
    }

    /// <summary>
    /// Adds the candidates to a list, in tree order. When <paramref name="host"/> is not null, the lists that have no candidate laid out
    /// by this box are added as a whole.
    /// </summary>
    public void CopyItems(ContainerBox? host, List<PendingOutOfFlowItem> items)
    {
        if (!_hasLists)
        {
            items.AddRange(_items);
            return;
        }

        // (the lists are nested as deep as the boxes: they are not walked with a recursion)
        var lists = new Stack<(PendingOutOfFlowList List, int Index)>();
        var offsets = new List<PhysicalOffset>();

        // The sum of the offsets, from the outermost, up to each one
        var sums = new List<PhysicalOffset> { PhysicalOffset.Zero };
        lists.Push((this, 0));
        while (lists.TryPop(out var current))
        {
            if (current.Index == current.List._items.Count)
            {
                if (offsets.Count > 0)
                {
                    offsets.RemoveAt(offsets.Count - 1);
                    sums.RemoveAt(sums.Count - 1);
                }

                continue;
            }

            lists.Push((current.List, current.Index + 1));
            var item = current.List._items[current.Index];
            var firstAddedOffset = Math.Max(0, offsets.Count - MaxAddedOffsets);
            if (item.Candidate is { } candidate)
            {
                var position = candidate.StaticPosition;
                for (var i = offsets.Count - 1; i >= firstAddedOffset; i--)
                {
                    position += offsets[i];
                }

                candidate.StaticPosition = firstAddedOffset > 0 ? position + sums[firstAddedOffset] : position;
                items.Add(item);
            }
            else if (host is not null && !item.List!.MayHaveHost(host))
            {
                var (_, list, offset) = item;
                for (var i = offsets.Count - 1; i >= firstAddedOffset; i--)
                {
                    list = Wrap(list!, offset);
                    offset = offsets[i];
                }

                if (firstAddedOffset > 0)
                {
                    list = Wrap(list!, offset);
                    offset = sums[firstAddedOffset];
                }

                items.Add(new PendingOutOfFlowItem(Candidate: null, list, offset));
            }
            else
            {
                offsets.Add(item.Offset);
                sums.Add(sums[^1] + item.Offset);
                lists.Push((item.List!, 0));
            }
        }

        static PendingOutOfFlowList Wrap(PendingOutOfFlowList list, PhysicalOffset offset)
        {
            var result = new PendingOutOfFlowList();
            result.Add(list, offset);
            return result;
        }
    }
}

/// <summary>An item of a <see cref="PendingOutOfFlowList"/>: a candidate, or a list of candidates with the offset of their static positions.</summary>
/// <param name="Candidate">The candidate, or null.</param>
/// <param name="List">The list of candidates, or null.</param>
/// <param name="Offset">The offset of the static positions of the candidates of the list.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PendingOutOfFlowItem(OutOfFlowCandidate? Candidate, PendingOutOfFlowList? List, PhysicalOffset Offset);
