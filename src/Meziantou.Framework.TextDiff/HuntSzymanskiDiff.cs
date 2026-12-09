using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

internal static class HuntSzymanskiDiff
{
    /// <summary>Diffs two regions of chunk codes, from 1 to <paramref name="codeCount"/>.</summary>
    internal static void Compute(ReadOnlySpan<int> left, ReadOnlySpan<int> right, int codeCount, DiffBudget budget, Span<bool> leftModified, Span<bool> rightModified)
    {
        leftModified.Fill(true);
        rightModified.Fill(true);

        // Trim the common prefix and suffix first, as the other three algorithms already do. The number
        // of candidate pairs is quadratic in the number of repeated chunks inside the searched region,
        // so keeping unchanged chunks out of that region matters more here than elsewhere.
        var leftStart = 0;
        var leftEnd = left.Length;
        var rightStart = 0;
        var rightEnd = right.Length;

        while (leftStart < leftEnd && rightStart < rightEnd && left[leftStart] == right[rightStart])
        {
            leftModified[leftStart] = false;
            rightModified[rightStart] = false;
            leftStart++;
            rightStart++;
        }

        while (leftStart < leftEnd && rightStart < rightEnd && left[leftEnd - 1] == right[rightEnd - 1])
        {
            leftEnd--;
            rightEnd--;
            leftModified[leftEnd] = false;
            rightModified[rightEnd] = false;
        }

        // The positions of each code on the right side, as linked lists in decreasing order: lastPositions gives the
        // last position of a code, and previousPositions the position before a given one. This replaces a dictionary
        // of strings and a list per distinct chunk.
        var lastPositions = ArrayPool<int>.Shared.Rent(codeCount + 1);
        var previousPositions = ArrayPool<int>.Shared.Rent(right.Length);
        try
        {
            lastPositions.AsSpan(0, codeCount + 1).Fill(-1);
            for (var i = rightStart; i < rightEnd; i++)
            {
                ref var last = ref lastPositions[right[i]];
                previousPositions[i] = last;
                last = i;
            }

            var nodes = new MatchNodes();
            for (var current = BuildCandidateLinks(left, leftStart, leftEnd, lastPositions, previousPositions, budget, nodes); current >= 0; current = nodes[current].Previous)
            {
                var node = nodes[current];
                leftModified[node.LeftIndex] = false;
                rightModified[node.RightIndex] = false;
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(lastPositions);
            ArrayPool<int>.Shared.Return(previousPositions);
        }
    }

    /// <summary>Returns the index in <paramref name="nodes"/> of the last match of a longest common subsequence, or -1.</summary>
    private static int BuildCandidateLinks(ReadOnlySpan<int> left, int leftStart, int leftEnd, int[] lastPositions, int[] previousPositions, DiffBudget budget, MatchNodes nodes)
    {
        var thresholds = new List<int>();
        var links = new List<int>(); // The index of a node in nodes

        for (var leftIndex = leftStart; leftIndex < leftEnd; leftIndex++)
        {
            // Without a match, every chunk of the region stays modified: it is reported as replaced
            if (budget.IsExpired())
                return -1;

            // The right positions are walked in decreasing order, so the lower bounds never increase within a row.
            // Once the candidate at position p is processed, thresholds[p] equals its right index (it was either
            // replaced or already equal), and a smaller right index therefore has its lower bound in [0, p]. The
            // thresholds before p are not changed by the candidates of this row that came before. Searching down from
            // the previous position gives the lower bound that a search of the whole list gives, so the thresholds and
            // the matches are the same, but a run of candidates that share a position costs a single comparison.
            //
            // A candidate that replaces the threshold of the same position as the previous one of the row also replaces
            // its node, and no node references the replaced one: the candidates of the row only link to lower positions,
            // and the next rows see the last node of each position. So the node of a position is only added once the
            // row moves to a lower position, with the link of the position below, which the row has not changed yet.
            var upper = thresholds.Count;
            var pendingPosition = -1;
            var pendingRightIndex = 0;
            for (var rightIndex = lastPositions[left[leftIndex]]; rightIndex >= 0; rightIndex = previousPositions[rightIndex])
            {
                var position = LowerBoundBelow(CollectionsMarshal.AsSpan(thresholds), upper, rightIndex);
                upper = position;

                if (position == thresholds.Count)
                {
                    thresholds.Add(rightIndex);
                    links.Add(-1); // Set when the node is added
                }
                else if (rightIndex < thresholds[position])
                {
                    thresholds[position] = rightIndex;
                }
                else
                {
                    continue;
                }

                if (position != pendingPosition)
                {
                    AddPendingNode(leftIndex, pendingPosition, pendingRightIndex, links, nodes);
                    pendingPosition = position;
                }

                pendingRightIndex = rightIndex;
            }

            AddPendingNode(leftIndex, pendingPosition, pendingRightIndex, links, nodes);
        }

        return links.Count == 0 ? -1 : links[^1];
    }

    private static void AddPendingNode(int leftIndex, int position, int rightIndex, List<int> links, MatchNodes nodes)
    {
        if (position >= 0)
        {
            links[position] = nodes.Add(new MatchNode(leftIndex, rightIndex, position > 0 ? links[position - 1] : -1));
        }
    }

    /// <summary>
    /// Returns the index of the first value that is not less than <paramref name="value"/>, when it is known to be at
    /// most <paramref name="upper"/>: <paramref name="values"/> is sorted, and the value at <paramref name="upper"/>, if
    /// any, is not less than <paramref name="value"/>. The search gallops down from <paramref name="upper"/> in steps of
    /// 1, 2, 4, ..., then searches the last step by halves, so its cost depends on the distance to the result.
    /// </summary>
    private static int LowerBoundBelow(ReadOnlySpan<int> values, int upper, int value)
    {
        // The result is in [low, high]: values[low - 1] < value, and values[high] >= value
        var low = 0;
        var high = upper;
        var step = 1;
        while (high > 0)
        {
            var probe = high - step;
            if (probe < 0)
                break;

            if (values[probe] < value)
            {
                low = probe + 1;
                break;
            }

            high = probe;
            step <<= 1;
        }

        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (values[middle] < value)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct MatchNode(int LeftIndex, int RightIndex, int Previous);

    /// <summary>
    /// The nodes, stored in blocks rather than as linked objects: a region with many repeated chunks creates millions
    /// of nodes, and the garbage collector had to trace each of them. Fixed-size blocks are never copied, and stay out
    /// of the large object heap, unlike the array of a growing list.
    /// </summary>
    private sealed class MatchNodes
    {
        private const int BlockShift = 12;
        private const int BlockSize = 1 << BlockShift; // 48 KB per block
        private const int BlockMask = BlockSize - 1;

        private readonly List<MatchNode[]> _blocks = [];
        private int _count;

        public MatchNode this[int index] => _blocks[index >> BlockShift][index & BlockMask];

        /// <summary>Adds <paramref name="node"/> and returns its index.</summary>
        public int Add(MatchNode node)
        {
            var offset = _count & BlockMask;
            if (offset is 0)
            {
                _blocks.Add(new MatchNode[BlockSize]);
            }

            _blocks[^1][offset] = node;
            return _count++;
        }
    }
}
