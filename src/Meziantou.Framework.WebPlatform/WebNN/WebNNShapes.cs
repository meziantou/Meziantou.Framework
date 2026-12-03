namespace Meziantou.Framework.WebPlatform.WebNN;

/// <summary>The operations on the shapes of the operands (https://webmachinelearning.github.io/webnn/#algorithms-broadcasting).</summary>
internal static class WebNNShapes
{
    public static int GetElementCount(ReadOnlySpan<int> shape)
    {
        var count = 1;
        foreach (var dimension in shape)
        {
            count *= dimension;
        }

        return count;
    }

    /// <summary>Returns the strides of the dimensions of a shape (row-major).</summary>
    public static int[] GetStrides(ReadOnlySpan<int> shape)
    {
        var strides = new int[shape.Length];
        var stride = 1;
        for (var i = shape.Length - 1; i >= 0; i--)
        {
            strides[i] = stride;
            stride *= shape[i];
        }

        return strides;
    }

    /// <summary>
    /// Returns the shape of two broadcast shapes (https://webmachinelearning.github.io/webnn/#biblio-numpy-broadcasting-rule):
    /// the dimensions are aligned on the right, and a dimension of 1 is stretched. Returns null when they are not compatible.
    /// </summary>
    public static int[]? BroadcastBidirectionally(ReadOnlySpan<int> a, ReadOnlySpan<int> b)
    {
        var rank = Math.Max(a.Length, b.Length);
        var result = new int[rank];
        for (var i = 0; i < rank; i++)
        {
            var dimensionA = i < rank - a.Length ? 1 : a[i - (rank - a.Length)];
            var dimensionB = i < rank - b.Length ? 1 : b[i - (rank - b.Length)];
            if (dimensionA != dimensionB && dimensionA != 1 && dimensionB != 1)
                return null;

            result[i] = Math.Max(dimensionA, dimensionB);
        }

        return result;
    }

    /// <summary>Returns whether a shape can be broadcast to another shape, without changing the target shape (unidirectional broadcasting).</summary>
    public static bool CanBroadcastTo(ReadOnlySpan<int> shape, ReadOnlySpan<int> target)
    {
        if (shape.Length > target.Length)
            return false;

        for (var i = 0; i < shape.Length; i++)
        {
            var dimension = shape[shape.Length - 1 - i];
            if (dimension != 1 && dimension != target[target.Length - 1 - i])
                return false;
        }

        return true;
    }

    /// <summary>
    /// Returns, for each element of a shape, the index of the element of a smaller shape broadcast to it.
    /// </summary>
    public static int[] GetBroadcastIndices(ReadOnlySpan<int> shape, ReadOnlySpan<int> target)
    {
        var count = GetElementCount(target);
        var result = new int[count];
        var sourceStrides = GetStrides(shape);
        var index = new int[target.Length];
        var offset = target.Length - shape.Length;
        for (var i = 0; i < count; i++)
        {
            var sourceIndex = 0;
            for (var d = 0; d < shape.Length; d++)
            {
                if (shape[d] != 1)
                {
                    sourceIndex += index[d + offset] * sourceStrides[d];
                }
            }

            result[i] = sourceIndex;
            Increment(index, target);
        }

        return result;
    }

    /// <summary>Increments a multi-dimensional index in row-major order.</summary>
    public static void Increment(int[] index, ReadOnlySpan<int> shape)
    {
        for (var d = shape.Length - 1; d >= 0; d--)
        {
            if (++index[d] < shape[d])
                return;

            index[d] = 0;
        }
    }

    public static IReadOnlyList<uint> ToPublic(int[] shape) => Array.ConvertAll(shape, d => (uint)d);
}
