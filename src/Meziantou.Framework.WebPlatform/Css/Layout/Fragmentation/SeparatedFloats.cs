namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The floats of a strip that are fragmented apart from the flow of their containing block (https://drafts.csswg.org/css-break-3/#parallel-flows:
/// a float is a parallel flow): each one is a flow of its own, with its own breaks (see <c>FragmentationFlow.AddSeparatedFloat</c>). And
/// the floats of the nested multi-column containers that are pushed to the next column.
/// </summary>
/// <remarks>
/// <para>
/// The floats are fragmented with the flow of their containing block: a break is between the line boxes of the float and between
/// the ones of the content beside it. When their line boxes are not aligned (another line height, a border, a margin), a
/// fragmentainer may have no such position, or only one that is too early: its content would overflow it, and is lost in the pages.
/// When the content of a float prevents a break that fits (<see cref="Request"/>), the floats that are not aligned with the content
/// beside them are separated from it, and the strip is laid out again.
/// </para>
/// <para>
/// The breaks of a separated float and the ones of the content beside it are not at the same position of the strip: the float ends,
/// in its last fragmentainer, beside another position of the content than in the strip. Its exclusion ends there
/// (<see cref="GetEndShift"/>): the content that follows the float, or that is beside it, is laid out again with it.
/// </para>
/// </remarks>
internal sealed class SeparatedFloats
{
    private const double Epsilon = 0.01;

    /// <summary>The maximum number of times floats are separated: the layout of the strip may change the alignment of the other floats.</summary>
    internal const int MaxSeparations = 8;

    /// <summary>The maximum number of layouts of the strip for the ends of the floats: the end of a float changes the position of the next ones.</summary>
    internal const int MaxEndUpdates = 32;

    /// <summary>
    /// The number of layouts after which the ends of the floats only move down. The position of a float changes the block size of the
    /// balanced columns, which changes the end of the float before it, and its position again: some of these layouts alternate and are
    /// never stable. The space after a float may then be larger than necessary, but the next float is not over it.
    /// </summary>
    private const int MaxFreeEndUpdates = 16;

    private readonly HashSet<ContainerBox> _boxes = [];

    /// <summary>The floats that are not separated: the flow of their container is shifted below them, see <see cref="FragmentationFlow.GetFloatAvoider"/>.</summary>
    private HashSet<ContainerBox>? _excluded;
    private Dictionary<ContainerBox, double>? _endShifts;
    private Dictionary<ContainerBox, FloatPush>? _nestedPushes;
    private HashSet<ContainerBox>? _requests;
    private int _separations;
    private int _endUpdates;
    private int _nestedPushUpdates;

    /// <summary>Whether the layout of the strip depends on its previous fragmentation.</summary>
    public bool HasInputs => _boxes.Count > 0 || _nestedPushes is not null;

    /// <summary>Returns whether a float is fragmented apart.</summary>
    public bool Contains(ContainerBox box) => _boxes.Contains(box);

    /// <summary>Returns the distance between the block-end margin edge of a float in the strip and the position of the content that its end is beside once both are fragmented.</summary>
    public double GetEndShift(ContainerBox box) => _endShifts is null ? 0 : _endShifts.GetValueOrDefault(box);

    /// <summary>
    /// The floats of the nested multi-column containers that do not fit in what remains of their column, and are pushed to the next
    /// one (see <see cref="FloatPusher"/>), or null. The strip keeps the ones of its own flow.
    /// </summary>
    public Dictionary<ContainerBox, FloatPush>? NestedPushes => _nestedPushes;

    /// <summary>Records that the content of a float prevents a break that fits.</summary>
    public void Request(ContainerBox box)
    {
        if (!_boxes.Contains(box) && _excluded?.Contains(box) != true)
        {
            (_requests ??= []).Add(box);
        }
    }

    /// <summary>
    /// Separates the floats that prevent a break that fits (see <see cref="Request"/>), with the other floats that are not aligned
    /// with the content beside them: the breaks of the content after the first ones change, the floats that they break would be
    /// found one after the other. Returns whether the strip must be laid out again.
    /// </summary>
    /// <param name="flow">The strip.</param>
    /// <param name="map">The breaks of the flow of the strip.</param>
    public bool UpdateBoxes(FragmentationFlow flow, FlowMap map)
    {
        if (_separations >= MaxSeparations)
            return false;

        var requests = _requests;
        _requests = null;
        var changed = false;
        Visit(flow, map, (extent, _, _) =>
        {
            var box = extent.Fragment.Box;
            if (extent.Flow.GetFloatMap(extent.Fragment) is not null)
            {
                requests?.Remove(box);
                if (_boxes.Remove(box))
                {
                    _endShifts?.Remove(box);
                    (_excluded ??= []).Add(box);
                    changed = true;
                }
            }
            else if (requests is not null && !_boxes.Contains(box) && _excluded?.Contains(box) != true && extent.CanBeSeparated && !extent.IsUnbreakable && extent.Flow.IsMisaligned(extent))
            {
                requests.Add(box);
            }
        });

        if (requests is { Count: > 0 })
        {
            _boxes.UnionWith(requests);
            changed = true;
        }

        if (changed)
        {
            // (the floats are pushed again from the start, as the ones of the strip)
            _nestedPushes = null;
            _nestedPushUpdates = 0;
            _separations++;
        }

        return changed;
    }

    /// <summary>
    /// Updates the ends of the separated floats beside the content of the flow of their container (see <see cref="GetEndShift"/>), and
    /// the floats that are pushed in the nested multi-column containers (see <see cref="NestedPushes"/>). Returns whether the strip
    /// must be laid out again.
    /// </summary>
    /// <param name="context">The layout pass.</param>
    /// <param name="flow">The strip.</param>
    /// <param name="map">The breaks of the flow of the strip.</param>
    public bool UpdateEnds(LayoutContext context, FragmentationFlow flow, FlowMap map)
    {
        var pushed = _nestedPushUpdates < FloatPusher.MaxPasses && UpdateNestedPushes(context, flow);
        if (pushed)
        {
            _nestedPushUpdates++;
        }

        if (_boxes.Count == 0 || _endUpdates >= MaxEndUpdates)
            return pushed;

        var changed = false;
        Visit(flow, map, (extent, extentMap, isNested) =>
        {
            var box = extent.Fragment.Box;
            if (!extent.IsSeparated || extent.Flow.GetDefiniteBox(extent.Fragment) is not { IsBoxDone: true, Map: { } floatMap } item)
                return;

            // (the end of a float that must be pushed is known once it is pushed. A float of a nested multi-column container that is not
            // pushed, because it would fit in a taller column, is broken where it is: the next floats are after its end in the next column)
            if (item.IsPushRequested && (pushed || !isNested || item.EndIndex <= floatMap.Map(item.Start).Index))
                return;

            var shift = 0d;
            if (extentMap.GetRange(item.EndIndex) is var (start, end))
            {
                // (the content of the next fragmentainer is not beside the float, even when the flow breaks before the end of the
                // float, e.g. a monolithic float that overflows the fragmentainer; a fragmentainer after the end of the flow has none
                // of its content)
                var floatEnd = item.EndIndex > floatMap.Map(item.Start).Index && double.IsFinite(start) ? start - extentMap.GetOffsetIn(item.EndIndex, start) + item.EndOffset + (extent.End - extent.BorderBoxEnd) : extent.End;
                shift = (end > start + Epsilon ? Math.Min(floatEnd, end) : floatEnd) - extent.End;
            }

            if (_endUpdates >= MaxFreeEndUpdates)
            {
                shift = Math.Max(shift, GetEndShift(box));
            }

            if (Math.Abs(shift - GetEndShift(box)) > Epsilon)
            {
                (_endShifts ??= [])[box] = shift;
                changed = true;
            }
        });

        if (changed)
        {
            _endUpdates++;
        }

        return changed || pushed;
    }

    /// <summary>Pushes the floats of the nested multi-column containers of a strip. Returns whether the strip must be laid out again.</summary>
    private bool UpdateNestedPushes(LayoutContext context, FragmentationFlow flow)
    {
        if (flow.NestedItems is not { } items)
            return false;

        var changed = false;
        foreach (var item in items)
        {
            if (item.Nested is not { } nested)
                continue;

            if (nested.Flow.Floats is not null)
            {
                var columns = new List<Fragmentainer>(nested.Columns.Count);
                var availableBlockSizes = new List<double>(nested.Columns.Count);
                foreach (var column in nested.Columns)
                {
                    columns.Add(new Fragmentainer(column.Start, column.End, column.BlockSize, column.DisplayOffset, default));
                    availableBlockSizes.Add(column.AvailableBlockSize);
                }

                changed |= FloatPusher.Update(context, nested.Flow, nested.Map, nested.Fragmentainers.BlockSizes, columns, ref _nestedPushes, availableBlockSizes);
            }

            changed |= UpdateNestedPushes(context, nested.Flow);
        }

        return changed;
    }

    /// <summary>Visits the floats of a strip and of its nested multi-column containers, with the breaks of their flow, and whether they are in a nested container.</summary>
    private static void Visit(FragmentationFlow flow, FlowMap map, Action<FloatExtent, FlowMap, bool> action, bool isNested = false)
    {
        if (flow.Floats is { } floats)
        {
            foreach (var extent in floats)
            {
                if ((extent.Flow.OwnerItem is { } owner ? owner.Map : map) is { } extentMap)
                {
                    action(extent, extentMap, isNested);
                }
            }
        }

        if (flow.NestedItems is not { } items)
            return;

        foreach (var item in items)
        {
            if (item.Nested is { } nested)
            {
                Visit(nested.Flow, nested.Map, action, isNested: true);
            }
        }
    }
}
