using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// A meta-adaptive tree (ISO/IEC 18181-1, section H.4.2) whose successive decisions on one property are searched instead of
/// being walked: a tree may compare a property with hundreds of values one after the other, and be too large for a table
/// (<see cref="JpegXlMaTreeTable"/>).
/// </summary>
/// <remarks>
/// The decisions on one property that follow each other in the tree are a group. Their split values, sorted, cut the values
/// of the property in intervals, and all the values of an interval leave the group by the same child: a leaf, or the first
/// decision of another group. A group is stored as its property, the number of its split values, the split values in
/// increasing order, then the exit of each interval: the index of a leaf, or the complement of the position of a group.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly ref struct JpegXlMaTreeSearch
{
    /// <summary>The length of a run of decisions on one property from which a search is shorter than the walk.</summary>
    public const int MinRun = 16;

    private readonly ReadOnlySpan<int> _groups;

    private JpegXlMaTreeSearch(ReadOnlySpan<int> groups) => _groups = groups;

    public bool IsEmpty => _groups.IsEmpty;

    /// <summary>Builds the groups of a tree.</summary>
    /// <param name="nodes">The nodes of the tree, each child after its parent; the first one is a decision.</param>
    /// <param name="height">The height of the tree (<see cref="JpegXlMaTreeProfile.Height"/>).</param>
    /// <param name="work">Scratch memory of the length of the tree.</param>
    /// <param name="scope">The scope of the memory.</param>
    /// <param name="search">Receives the tree.</param>
    /// <returns>The memory of the groups, which the caller disposes.</returns>
    public static Av1PooledArray<int> Create(ReadOnlySpan<JpegXlMaTreeNode> nodes, int height, Span<int> work, AllocationScope scope, out JpegXlMaTreeSearch search)
    {
        // The number of decisions of the group under each node, counted from the last node: the children follow their parent
        var decisionCount = 0;
        var groupCount = 1;
        for (var i = nodes.Length - 1; i >= 0; i--)
        {
            ref readonly var node = ref nodes[i];
            if (node.IsLeaf)
                continue;

            decisionCount++;
            var size = 1;
            foreach (var child in (ReadOnlySpan<int>)[node.LeftOrContext, node.RightOrPredictor])
            {
                if (nodes[child].Property == node.Property)
                {
                    size += work[child];
                }
                else if (!nodes[child].IsLeaf)
                {
                    groupCount++;
                }
            }

            work[i] = size;
        }

        var length = (2 * decisionCount) + (3 * groupCount);
        var buffer = Av1PooledArray<int>.Rent(scope, length, clear: false);
        var groups = buffer.Span[..length];
        Span<int> parents = stackalloc int[height];

        // A group that is not built yet holds the index of its first decision
        groups[0] = 0;
        var end = GetLength(work[0]);
        for (var position = 0; position < end;)
        {
            var current = groups[position];
            var property = nodes[current].Property;
            var count = work[current];
            groups[position] = property;
            groups[position + 1] = count;
            var value = position + 2;
            var exit = value + count;

            // From the smallest values to the largest: the right child, the split value, then the left child
            var depth = 0;
            while (true)
            {
                while (nodes[current].Property == property)
                {
                    parents[depth++] = current;
                    current = nodes[current].RightOrPredictor;
                }

                if (nodes[current].IsLeaf)
                {
                    groups[exit++] = current;
                }
                else
                {
                    groups[exit++] = ~end;
                    groups[end] = current;
                    end += GetLength(work[current]);
                }

                if (depth == 0)
                    break;

                ref readonly var parent = ref nodes[parents[--depth]];
                groups[value++] = parent.ValueOrOffset;
                current = parent.LeftOrContext;
            }

            position += GetLength(count);
        }

        search = new JpegXlMaTreeSearch(groups);
        return buffer;

        static int GetLength(int count) => (2 * count) + 3;
    }

    /// <summary>Returns the leaf of a sample from its properties.</summary>
    /// <param name="properties">The properties of the sample.</param>
    /// <param name="steps">Incremented by the number of comparisons.</param>
    public int GetLeaf(ReadOnlySpan<int> properties, ref long steps)
    {
        var groups = _groups;
        var position = 0;
        while (true)
        {
            var value = properties[groups[position]];
            var count = groups[position + 1];
            var splitValues = groups.Slice(position + 2, count);
            steps += BitOperations.Log2((uint)count) + 1;

            // The number of split values below the value
            var low = 0;
            var high = count;
            while (low < high)
            {
                var middle = (low + high) >> 1;
                if (value > splitValues[middle])
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            var exit = groups[position + 2 + count + low];
            if (exit >= 0)
                return exit;

            position = ~exit;
        }
    }
}
