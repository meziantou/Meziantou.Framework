using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Evaluates a large MA tree whose decisions test the properties 9 to 15, and optionally the position (2 and 3), without a
/// branch per decision, as <see cref="JpegXlMaTreeTable"/> does for smaller trees of any property. The tree is cut in groups:
/// the largest subtrees of at most 64 leaves. A first mask, one bit per group, gives the group a sample reaches, then a second
/// one, one bit per leaf of that group, gives the leaf: a sample reads two words per property whatever the number of leaves.
/// </summary>
/// <remarks>
/// The bit of a group (or of a leaf) is cleared by every decision that rules it out: a decision that is true rules out nothing,
/// and one that is false rules out its left child, which comes first. The first bit left is the one the decisions select. The
/// masks of a property are a table by value, from the smallest split value of the property to the largest one plus one, which
/// also stand for the values below and above them.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly ref struct JpegXlMaTreeGroupTable
{
    private const int WordBits = 64;
    private const int MaxEntries = 8192;
    private const int FirstNeighborProperty = 9;
    private const int SlotCount = JpegXlMaTree.WeightedProperty + 1;

    // The masks of the groups, then those of the leaves of each group: _entryCount words each, where the table of each
    // property starts at the offset of its slot. Then the leaves, 64 per group
    private readonly ReadOnlySpan<ulong> _buffer;
    private readonly int _entryCount;
    private readonly int _leafOffset;
    private readonly Slot _row;
    private readonly Slot _column;
    private readonly Slot _gradient;
    private readonly Slot _leftMinusTopLeft;
    private readonly Slot _topLeftMinusTop;
    private readonly Slot _topMinusTopRight;
    private readonly Slot _topMinusTopTop;
    private readonly Slot _leftMinusLeftLeft;
    private readonly Slot _weightedError;

    private JpegXlMaTreeGroupTable(ReadOnlySpan<ulong> buffer, int entryCount, int leafOffset, scoped ReadOnlySpan<Slot> slots)
    {
        _buffer = buffer;
        _entryCount = entryCount;
        _leafOffset = leafOffset;
        _row = slots[2];
        _column = slots[3];
        _gradient = slots[9];
        _leftMinusTopLeft = slots[10];
        _topLeftMinusTop = slots[11];
        _topMinusTopRight = slots[12];
        _topMinusTopTop = slots[13];
        _leftMinusLeftLeft = slots[14];
        _weightedError = slots[JpegXlMaTree.WeightedProperty];
    }

    /// <summary>Creates the table of the tree of a channel, in memory that the caller disposes once the table is not used anymore.</summary>
    /// <param name="nodes">The nodes of the tree; the children of a node follow it.</param>
    /// <param name="decoder">The decoder of the stream of the tree, which gives the clusters of the contexts.</param>
    /// <param name="sampleCount">The number of samples of the channel.</param>
    /// <param name="scope">The scope of the memory.</param>
    /// <param name="table">Receives the table.</param>
    /// <param name="testsPosition">Whether a decision tests the row or the column of the sample.</param>
    /// <returns>The memory of the table, or <see langword="null"/> when the tree tests another property or is made of too many groups, or when the table is too large for the samples.</returns>
    public static Av1PooledArray<ulong>? TryCreate(ReadOnlySpan<JpegXlMaTreeNode> nodes, JpegXlEntropyDecoder decoder, long sampleCount, AllocationScope scope, out JpegXlMaTreeGroupTable table, out bool testsPosition)
    {
        table = default;
        testsPosition = false;

        // Building the table costs a few operations per word and per node: it has to be less than evaluating the samples
        if (nodes[0].IsLeaf || nodes.Length > sampleCount)
            return null;

        Span<int> smallest = stackalloc int[SlotCount];
        Span<int> largest = stackalloc int[SlotCount];
        smallest.Fill(int.MaxValue);
        largest.Fill(int.MinValue);
        foreach (ref readonly var node in nodes)
        {
            if (node.IsLeaf)
                continue;

            var property = node.Property;
            if (property is not (2 or 3 or (>= FirstNeighborProperty and <= JpegXlMaTree.WeightedProperty)))
                return null;

            testsPosition |= property < FirstNeighborProperty;
            smallest[property] = Math.Min(smallest[property], node.ValueOrOffset);
            largest[property] = Math.Max(largest[property], node.ValueOrOffset);
        }

        // The slot of each property; the first entry is the one of the properties that no decision tests
        Span<Slot> slots = stackalloc Slot[SlotCount];
        slots.Clear();
        var entryCount = 1;
        for (var property = 0; property < SlotCount; property++)
        {
            if (smallest[property] > largest[property])
                continue;

            var length = (long)largest[property] - smallest[property] + 2;
            if (entryCount + length > MaxEntries)
                return null;

            slots[property] = new Slot(smallest[property], (int)length - 1, entryCount);
            entryCount += (int)length;
        }

        using var placeBuffer = Av1PooledArray<NodePlace>.Rent(scope, nodes.Length, clear: false);
        var places = placeBuffer.Span[..nodes.Length];
        for (var i = nodes.Length - 1; i >= 0; i--)
        {
            ref readonly var node = ref nodes[i];
            var leafCount = node.IsLeaf ? 1 : places[node.LeftOrContext].LeafCount + places[node.RightOrPredictor].LeafCount;
            places[i] = new NodePlace(leafCount, leafCount <= WordBits ? 1 : places[node.LeftOrContext].GroupCount + places[node.RightOrPredictor].GroupCount, 0, 0);
        }

        var groupCount = places[0].GroupCount;
        var wordCount = ((long)entryCount * (1 + groupCount)) + ((long)groupCount * WordBits);
        if (groupCount > WordBits || wordCount > sampleCount)
            return null;

        var buffer = Av1PooledArray<ulong>.Rent(scope, wordCount, clear: false);
        var leafOffset = entryCount * (1 + groupCount);
        var words = buffer.Span[..(int)wordCount];
        var leaves = words[leafOffset..];
        words[..leafOffset].Fill(ulong.MaxValue);
        leaves.Clear();

        // The properties tested above the groups, then in each group
        Span<uint> testedProperties = stackalloc uint[1 + WordBits];
        testedProperties.Clear();
        SetPlace(ref places[0], 0);
        for (var i = 0; i < nodes.Length; i++)
        {
            ref readonly var node = ref nodes[i];
            var place = places[i];
            if (node.IsLeaf)
            {
                // The leaf, the cluster of its context from the bit 24 on and its predictor from the bit 32 on (a tree has fewer
                // than 2^24 nodes, and a stream fewer than 256 clusters)
                leaves[(place.Group * WordBits) + place.First] = (uint)(i | (decoder.GetCluster(node.LeftOrContext) << 24)) | ((ulong)(uint)node.RightOrPredictor << 32);
                continue;
            }

            ref var left = ref places[node.LeftOrContext];
            ref var right = ref places[node.RightOrPredictor];
            int leftCount;
            if (place.Group >= 0)
            {
                leftCount = left.LeafCount;
                left = left with { Group = place.Group, First = place.First };
                right = right with { Group = place.Group, First = place.First + leftCount };
            }
            else
            {
                leftCount = left.GroupCount;
                SetPlace(ref left, place.First);
                SetPlace(ref right, place.First + leftCount);
            }

            // A decision is false for the values up to its split value, and rules out its left child: it is first recorded
            // at its split value
            var slot = slots[node.Property];
            words[((1 + place.Group) * entryCount) + slot.Offset + (node.ValueOrOffset - slot.Low)] &= ~((ulong.MaxValue >> (WordBits - leftCount)) << place.First);
            testedProperties[1 + place.Group] |= 1u << node.Property;
        }

        // The masks are then combined from the largest value down
        for (var index = 0; index <= groupCount; index++)
        {
            for (var properties = testedProperties[index]; properties != 0; properties &= properties - 1)
            {
                var slot = slots[BitOperations.TrailingZeroCount(properties)];
                var masks = words.Slice((index * entryCount) + slot.Offset, slot.Last + 1);
                for (var position = masks.Length - 2; position >= 0; position--)
                {
                    masks[position] &= masks[position + 1];
                }
            }
        }

        table = new JpegXlMaTreeGroupTable(words, entryCount, leafOffset, slots);
        return buffer;

        // Places a node that is under a decision above the groups: the node is a group, or a decision above the next ones
        static void SetPlace(ref NodePlace place, int firstGroup)
            => place = place.LeafCount <= WordBits ? place with { Group = firstGroup, First = 0 } : place with { Group = -1, First = firstGroup };
    }

    /// <summary>Returns the leaf of a sample: the index of its node in the low 24 bits, the cluster of its context in the 8 next ones, and its predictor from the bit 32 on.</summary>
    /// <typeparam name="TPosition">Whether the tree tests the position: <see cref="TestsPosition"/> or <see cref="IgnoresPosition"/>.</typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong GetCell<TPosition>(int x, int y, int maxError, long left, long top, long topLeft, long topRight, long leftLeft, long topTop)
    {
        // The properties are those of the general loop of the Modular decoder. Every entry is below _entryCount (see Slot), and
        // the buffer has _entryCount masks for the groups, then for the leaves of each group
        var gradient = _gradient.GetEntry((int)(left + top - topLeft));
        var leftMinusTopLeft = _leftMinusTopLeft.GetEntry((int)(left - topLeft));
        var topLeftMinusTop = _topLeftMinusTop.GetEntry((int)(topLeft - top));
        var topMinusTopRight = _topMinusTopRight.GetEntry((int)(top - topRight));
        var topMinusTopTop = _topMinusTopTop.GetEntry((int)(top - topTop));
        var leftMinusLeftLeft = _leftMinusLeftLeft.GetEntry((int)(left - leftLeft));
        var weightedError = _weightedError.GetEntry(maxError);
        ref var masks = ref unsafe(MemoryMarshal.GetReference(_buffer));
        var mask = Combine(ref masks, topLeftMinusTop, topMinusTopRight, topMinusTopTop) & Combine(ref masks, gradient, leftMinusTopLeft, leftMinusLeftLeft) & unsafe(Unsafe.Add(ref masks, weightedError));
        nuint row = 0;
        nuint column = 0;
        if (typeof(TPosition) == typeof(TestsPosition))
        {
            row = _row.GetEntry(y);
            column = _column.GetEntry(x);
            mask &= unsafe(Unsafe.Add(ref masks, row)) & unsafe(Unsafe.Add(ref masks, column));
        }

        // The decisions always leave a group and a leaf of it: the number of zeros is below the number of groups, then below 64
        var group = BitOperations.TrailingZeroCount(mask);
        masks = ref unsafe(Unsafe.Add(ref masks, (nuint)(uint)((group + 1) * _entryCount)));
        mask = Combine(ref masks, topLeftMinusTop, topMinusTopRight, topMinusTopTop) & Combine(ref masks, gradient, leftMinusTopLeft, leftMinusLeftLeft) & unsafe(Unsafe.Add(ref masks, weightedError));
        if (typeof(TPosition) == typeof(TestsPosition))
        {
            mask &= unsafe(Unsafe.Add(ref masks, row)) & unsafe(Unsafe.Add(ref masks, column));
        }

        return _buffer[_leafOffset + (group * WordBits) + BitOperations.TrailingZeroCount(mask)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Combine(ref ulong masks, nuint entry0, nuint entry1, nuint entry2)
        => unsafe(Unsafe.Add(ref masks, entry0)) & unsafe(Unsafe.Add(ref masks, entry1)) & unsafe(Unsafe.Add(ref masks, entry2));

    /// <summary>Tells <see cref="GetCell"/> that decisions test the position of the sample.</summary>
    internal readonly struct TestsPosition;

    /// <summary>Tells <see cref="GetCell"/> that no decision tests the position of the sample.</summary>
    internal readonly struct IgnoresPosition;

    /// <summary>
    /// The table of a property: its smallest value, its last position, and the offset of its first entry. The entries from the
    /// first position to the last one are within the entries of the table.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Slot(int low, int last, int offset)
    {
        private readonly long _low = low;
        private readonly long _last = last;
        private readonly long _offset = offset;

        public int Low => (int)_low;

        public int Last => (int)_last;

        public int Offset => (int)_offset;

        /// <summary>Gets the entry of a value: the one of the nearest value the table holds, selected without a branch.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public nuint GetEntry(int value)
        {
            var position = value - _low;
            position &= ~(position >> 63);
            var beyond = _last - position;
            position += beyond & (beyond >> 63);
            return (nuint)(position + _offset);
        }
    }

    /// <summary>Where a node is: its number of leaves and of groups, its group (-1 above the groups), and its first leaf in the group or its first group.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct NodePlace(int LeafCount, int GroupCount, int Group, int First);
}
