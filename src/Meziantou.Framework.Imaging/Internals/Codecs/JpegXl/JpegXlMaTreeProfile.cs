using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>What the nodes of a meta-adaptive tree need to evaluate a sample: the properties they test, and how far a sample may walk.</summary>
/// <param name="UsedPredictors">The predictors of the leaves, one bit each.</param>
/// <param name="UsesWeighted">Whether a leaf uses the weighted predictor or a decision tests its property.</param>
/// <param name="UsedProperties">The properties below 16 that the decisions test, one bit each.</param>
/// <param name="MaxProperty">The largest property that a decision tests, at least 15.</param>
/// <param name="Height">The largest number of decisions between the root and a leaf.</param>
/// <param name="LongestRun">The largest number of successive decisions on the same property.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct JpegXlMaTreeProfile(int UsedPredictors, bool UsesWeighted, int UsedProperties, int MaxProperty, int Height, int LongestRun)
{
    /// <summary>Reads the nodes of a tree.</summary>
    /// <param name="nodes">The nodes, each child after its parent.</param>
    /// <param name="work">Scratch memory of the length of the tree.</param>
    public static JpegXlMaTreeProfile Create(ReadOnlySpan<JpegXlMaTreeNode> nodes, Span<int> work)
    {
        var usedPredictors = 0;
        var usesWeighted = false;
        var usedProperties = 0;
        var maxProperty = JpegXlMaTree.WeightedProperty;
        var height = 0;
        var longestRun = 0;

        // The number of decisions above each node, and in the high half those just above it on one property: a tree is at
        // most 2048 nodes tall
        work[0] = 0;
        for (var i = 0; i < nodes.Length; i++)
        {
            ref readonly var node = ref nodes[i];
            if (node.IsLeaf)
            {
                usedPredictors |= 1 << node.RightOrPredictor;
                continue;
            }

            var depth = (work[i] & 0xFFFF) + 1;
            var run = (work[i] >> 16) + 1;
            height = Math.Max(height, depth);
            longestRun = Math.Max(longestRun, run);
            usesWeighted |= node.Property == JpegXlMaTree.WeightedProperty;
            maxProperty = Math.Max(maxProperty, node.Property);
            usedProperties |= node.Property < 16 ? 1 << node.Property : 0;
            work[node.LeftOrContext] = depth | (nodes[node.LeftOrContext].Property == node.Property ? run << 16 : 0);
            work[node.RightOrPredictor] = depth | (nodes[node.RightOrPredictor].Property == node.Property ? run << 16 : 0);
        }

        return new JpegXlMaTreeProfile(usedPredictors, usesWeighted || (usedPredictors & (1 << 6)) != 0, usedProperties, maxProperty, height, longestRun);
    }
}
