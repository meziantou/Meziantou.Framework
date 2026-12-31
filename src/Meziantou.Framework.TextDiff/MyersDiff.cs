using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework;

internal static class MyersDiff
{
    private const int StackAllocationThreshold = 64; // The two buffers stay under 512 bytes on the stack
    private const int CodeStackAllocationThreshold = 256;

    // The points of the diagonals a search has not reached. They lose against any point of the region, even after the
    // search moves them by one.
    private const int UnreachedForward = int.MinValue / 2;
    private const int UnreachedBackward = int.MaxValue / 2;

    /// <summary>Diffs two regions of chunk codes, and writes whether each chunk is modified to
    /// <paramref name="leftModified"/> and <paramref name="rightModified"/>, which have the same lengths.</summary>
    internal static void Compute(ReadOnlySpan<int> left, ReadOnlySpan<int> right, DiffBudget budget, Span<bool> leftModified, Span<bool> rightModified)
    {
        leftModified.Clear();
        rightModified.Clear();
        FindModified(left, right, budget, leftModified, rightModified);
        Optimize(leftModified, new CodeEquality(left));
        Optimize(rightModified, new CodeEquality(right));
    }

    /// <summary>
    /// Marks the chunks that are not part of a longest common subsequence of the two regions, without sliding the
    /// changes. <paramref name="leftModified"/> and <paramref name="rightModified"/> must be cleared.
    /// </summary>
    internal static void FindModified(ReadOnlySpan<int> left, ReadOnlySpan<int> right, DiffBudget budget, Span<bool> leftModified, Span<bool> rightModified)
    {
        // Each search only keeps the points it reached at its last step: at most one per step, and one more on each side
        // for the diagonals next to them. Large buffers come from the pool: for many thousand chunks, they were arrays of
        // the large object heap, whose allocations trigger full garbage collections.
        var frontLength = (int)(((long)left.Length + right.Length) / 2) + 4;
        int[]? forwardArray = null;
        int[]? backwardArray = null;
        try
        {
            var forward = frontLength <= StackAllocationThreshold ? stackalloc int[StackAllocationThreshold] : (forwardArray = ArrayPool<int>.Shared.Rent(frontLength));
            var backward = frontLength <= StackAllocationThreshold ? stackalloc int[StackAllocationThreshold] : (backwardArray = ArrayPool<int>.Shared.Rent(frontLength));
            LongCommonSubsequence(left, leftModified, 0, left.Length, right, rightModified, 0, right.Length, forward[..frontLength], backward[..frontLength], budget);
        }
        finally
        {
            DiffAlgorithmHelpers.Return(forwardArray);
            DiffAlgorithmHelpers.Return(backwardArray);
        }
    }

    /// <summary>
    /// Diffs two regions without a search when the chunks that occur on both sides are the same, in the same order: they
    /// are the only longest common subsequence. Texts without a common chunk are such regions, as are texts whose changes
    /// only replace, add or remove chunks that occur on one side. Returns <see langword="false"/>, and writes nothing,
    /// for the other regions.
    /// </summary>
    internal static bool TryFindModifiedWithoutSearch(ReadOnlySpan<int> left, ReadOnlySpan<int> right, int codeCount, DiffBudget budget, Span<bool> leftModified, Span<bool> rightModified)
    {
        // The search reports a region as replaced when the time limit is reached, and an edit cost limit can give
        // a diff that is not minimal
        if (budget.MaxEditCost != int.MaxValue || budget.IsExpired())
            return false;

        byte[]? sidesArray = null;
        var sides = codeCount < CodeStackAllocationThreshold ? stackalloc byte[CodeStackAllocationThreshold] : (sidesArray = ArrayPool<byte>.Shared.Rent(codeCount + 1));
        try
        {
            sides = sides[..(codeCount + 1)];
            sides.Clear();
            foreach (var code in left)
            {
                sides[code] = 1;
            }

            foreach (var code in right)
            {
                sides[code] |= 2;
            }

            var leftIndex = 0;
            var rightIndex = 0;
            while (true)
            {
                while (leftIndex < left.Length && sides[left[leftIndex]] is not 3)
                {
                    leftIndex++;
                }

                while (rightIndex < right.Length && sides[right[rightIndex]] is not 3)
                {
                    rightIndex++;
                }

                if (leftIndex == left.Length || rightIndex == right.Length)
                    break;

                if (left[leftIndex] != right[rightIndex])
                    return false;

                leftIndex++;
                rightIndex++;
            }

            if (leftIndex != left.Length || rightIndex != right.Length)
                return false;

            for (var i = 0; i < left.Length; i++)
            {
                leftModified[i] = sides[left[i]] is not 3;
            }

            for (var i = 0; i < right.Length; i++)
            {
                rightModified[i] = sides[right[i]] is not 3;
            }

            return true;
        }
        finally
        {
            DiffAlgorithmHelpers.Return(sidesArray);
        }
    }

    /// <summary>Slides each run of modified chunks of <paramref name="chunks"/> as far forward as it can go.</summary>
    internal static void Optimize(ReadOnlySpan<string> chunks, IEqualityComparer<string> comparer, Span<bool> modified)
        => Optimize(modified, new ChunkEquality(chunks, comparer));

    private static void Optimize<TEquality>(Span<bool> modified, TEquality data)
        where TEquality : IIndexEquality, allows ref struct
    {
        var startPos = 0;
        while (startPos < modified.Length)
        {
            while (startPos < modified.Length && !modified[startPos])
            {
                startPos++;
            }

            if (startPos >= modified.Length)
                break;

            // Slide the run of modified chunks forward while the chunk following the run is identical
            // to the first chunk of the run. endPos only ever moves forward, so sliding a run of length L
            // over a uniform region of length S costs O(L + S) instead of O(L * S).
            var endPos = startPos;
            while (true)
            {
                while (endPos < modified.Length && modified[endPos])
                {
                    endPos++;
                }

                if (endPos >= modified.Length || !data.AreEqual(startPos, endPos))
                    break;

                modified[startPos] = false;
                modified[endPos] = true;
                startPos++;
                endPos++;

                // Sliding over a single unmodified chunk merges the run with the one that follows it.
                while (startPos < endPos && !modified[startPos])
                {
                    startPos++;
                }
            }

            startPos = endPos;
        }
    }

    /// <summary>
    /// Finds the point where the shortest edit script of the region crosses its middle diagonal. Returns
    /// <see langword="false"/> when the region must be reported as replaced: the time limit is reached, or the edit cost
    /// limit is reached before the search moves away from the corners of the region.
    /// </summary>
    /// <remarks>
    /// Diagonal k holds the points where x - y = k. At step d, the forward search has a point on the diagonals
    /// -d, -d + 2, ..., d, and the backward search on the same diagonals shifted by the difference of the lengths.
    /// <paramref name="forward"/> and <paramref name="backward"/> hold the x of these points without gaps, one per
    /// diagonal, starting at index 1. A step reads the points of the previous step at the same index and at the one before,
    /// so walking the points from the last one updates them in place.
    /// </remarks>
    private static bool ShortestMiddleSnake(ReadOnlySpan<int> left, ReadOnlySpan<int> right, Span<int> forward, Span<int> backward, DiffBudget budget, out SMSRD result)
    {
        var delta = left.Length - right.Length;
        var oddDelta = (delta & 1) != 0;
        var maxD = (int)(((long)left.Length + right.Length) / 2) + 1;

        // The diagonals that do not cross the region cannot reach its other corner. With an edit cost limit, the split
        // depends on which points left the region, so all the diagonals are searched.
        var minDiagonal = int.MinValue / 2;
        var maxDiagonal = int.MaxValue / 2;
        if (budget.MaxEditCost == int.MaxValue)
        {
            minDiagonal = -right.Length;
            maxDiagonal = left.Length;
        }

        // Step 0 reads these points as the ones of a previous step
        var forwardRange = new FrontRange(1, 1);
        var backwardRange = new FrontRange(1, 1);
        forward[1] = 0;
        backward[1] = left.Length + 1;

        for (var d = 0; d <= maxD; d++)
        {
            if (budget.IsExpired())
            {
                result = default;
                return false;
            }

            // Iteration d finds edit scripts of 2d-1 or 2d edits. Past the limit, split the region at the furthest
            // point the previous iteration reached, as git does: the diff stays valid but may not be minimal.
            if ((2L * d) - 1 > budget.MaxEditCost)
                return FindFurthestPoint(left.Length, right.Length, forward, backward, d - 1, out result);

            forward[forwardRange.First - 1] = UnreachedForward;
            forward[forwardRange.Last + 1] = UnreachedForward;
            forwardRange = FrontRange.Create(-d, d, minDiagonal, maxDiagonal);
            MoveForward(left, right, forward, forwardRange, FirstDiagonal(-d));

            // The two searches can only meet on the diagonals that both of them reached
            if (oddDelta && TryFindOverlap(forward, forwardRange, backward, backwardRange, (delta + 1) / 2, FirstDiagonal(-d), out result))
                return true;

            backward[backwardRange.First - 1] = UnreachedBackward;
            backward[backwardRange.Last + 1] = UnreachedBackward;
            backwardRange = FrontRange.Create(delta - d, d, minDiagonal, maxDiagonal);
            MoveBackward(left, right, backward, backwardRange, FirstDiagonal(delta - d));

            if (!oddDelta && TryFindOverlap(forward, forwardRange, backward, backwardRange, delta / 2, FirstDiagonal(-d), out result))
                return true;
        }

        throw new InvalidOperationException("Diff algorithm failed to find a middle snake.");

        // The diagonal of index 0, before the first one
        static int FirstDiagonal(int diagonal) => diagonal - 2;
    }

    /// <summary>Moves each point of the forward search by one edit, then along the chunks that match.</summary>
    /// <param name="left">The left chunks of the region.</param>
    /// <param name="right">The right chunks of the region.</param>
    /// <param name="front">The x of the points of the previous step, replaced with the ones of this step.</param>
    /// <param name="range">The indexes of the points of this step.</param>
    /// <param name="diagonal">The diagonal of the index 0 of <paramref name="front"/>.</param>
    private static void MoveForward(ReadOnlySpan<int> left, ReadOnlySpan<int> right, Span<int> front, FrontRange range, int diagonal)
    {
        var i = range.Last;
        if (Vector128.IsHardwareAccelerated)
        {
            var diagonals = Vector128.Create(diagonal + (2 * (i + 1))) + (Vector128<int>.Indices * 2);
            for (; i - range.First >= Vector128<int>.Count - 1; i -= Vector128<int>.Count)
            {
                diagonals -= Vector128.Create(2 * Vector128<int>.Count);
                var first = i - Vector128<int>.Count + 1;
                var x = Vector128.Max(Load(front, first - 1) + Vector128<int>.One, Load(front, first));
                Store(front, first, x);

                if (!HasMatch(left, right, x, x - diagonals))
                    continue;

                for (var j = 0; j < Vector128<int>.Count; j++)
                {
                    front[i - j] = FollowForward(left, right, front[i - j], diagonal + (2 * (i - j)));
                }
            }
        }

        for (; i >= range.First; i--)
        {
            front[i] = FollowForward(left, right, Math.Max(front[i - 1] + 1, front[i]), diagonal + (2 * i));
        }
    }

    /// <summary>Moves each point of the backward search by one edit, then along the chunks that match.</summary>
    /// <inheritdoc cref="MoveForward" path="/param"/>
    private static void MoveBackward(ReadOnlySpan<int> left, ReadOnlySpan<int> right, Span<int> front, FrontRange range, int diagonal)
    {
        var i = range.Last;
        if (Vector128.IsHardwareAccelerated)
        {
            var diagonals = Vector128.Create(diagonal + (2 * (i + 1))) + (Vector128<int>.Indices * 2);
            for (; i - range.First >= Vector128<int>.Count - 1; i -= Vector128<int>.Count)
            {
                diagonals -= Vector128.Create(2 * Vector128<int>.Count);
                var first = i - Vector128<int>.Count + 1;
                var x = Vector128.Min(Load(front, first - 1), Load(front, first) - Vector128<int>.One);
                Store(front, first, x);

                // The chunks to compare are the ones before the points
                var previousX = x - Vector128<int>.One;
                if (!HasMatch(left, right, previousX, previousX - diagonals))
                    continue;

                for (var j = 0; j < Vector128<int>.Count; j++)
                {
                    front[i - j] = FollowBackward(left, right, front[i - j], diagonal + (2 * (i - j)));
                }
            }
        }

        for (; i >= range.First; i--)
        {
            front[i] = FollowBackward(left, right, Math.Min(front[i - 1], front[i] - 1), diagonal + (2 * i));
        }
    }

    /// <summary>Returns whether the left chunk at <paramref name="x"/> and the right chunk at <paramref name="y"/> match
    /// in a lane. The positions outside of the region do not match.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool HasMatch(ReadOnlySpan<int> left, ReadOnlySpan<int> right, Vector128<int> x, Vector128<int> y)
    {
        var inRegion = (Vector128.LessThan(x.AsUInt32(), Vector128.Create((uint)left.Length)) & Vector128.LessThan(y.AsUInt32(), Vector128.Create((uint)right.Length))).AsInt32();

        // Where nothing matches, the points of the next diagonals are one chunk further on the left side, and one chunk
        // before on the right side: the chunks to compare are next to each other
        var firstX = x.ToScalar();
        if ((Vector128.Equals(x, Vector128.Create(firstX) + Vector128<int>.Indices) & inRegion) == Vector128<int>.AllBitsSet)
        {
            var reversedRightCodes = Load(right, y.GetElement(Vector128<int>.Count - 1));
            return Vector128.EqualsAny(Load(left, firstX), Vector128.Shuffle(reversedRightCodes, Vector128.Create(3, 2, 1, 0)));
        }

        // The lanes outside of the region read the first chunks, and are ignored
        var leftCodes = Gather(left, x & inRegion);
        var rightCodes = Gather(right, y & inRegion);
        return (Vector128.Equals(leftCodes, rightCodes) & inRegion) != Vector128<int>.Zero;
    }

    /// <summary>Returns the end of the matching chunks that start at <paramref name="x"/> on a diagonal.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FollowForward(ReadOnlySpan<int> left, ReadOnlySpan<int> right, int x, int diagonal)
    {
        var y = x - diagonal;
        if (Vector128.IsHardwareAccelerated)
        {
            // The number of matching chunks is hard to predict in texts with many repeated chunks, so this counts them
            // without a branch per chunk
            while (x <= left.Length - Vector128<int>.Count && y <= right.Length - Vector128<int>.Count)
            {
                var mismatches = GetMismatches(Load(left, x), Load(right, y));
                if (mismatches != 0)
                    return x + (BitOperations.TrailingZeroCount(mismatches) / 16);

                x += Vector128<int>.Count;
                y += Vector128<int>.Count;
            }
        }

        while ((uint)x < (uint)left.Length && (uint)y < (uint)right.Length && left[x] == right[y])
        {
            x++;
            y++;
        }

        return x;
    }

    /// <summary>Returns the start of the matching chunks that end before <paramref name="x"/> on a diagonal.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FollowBackward(ReadOnlySpan<int> left, ReadOnlySpan<int> right, int x, int diagonal)
    {
        var y = x - diagonal;
        if (Vector128.IsHardwareAccelerated)
        {
            while (x >= Vector128<int>.Count && y >= Vector128<int>.Count)
            {
                var mismatches = GetMismatches(Load(left, x - Vector128<int>.Count), Load(right, y - Vector128<int>.Count));
                if (mismatches != 0)
                    return x - (BitOperations.LeadingZeroCount(mismatches) / 16);

                x -= Vector128<int>.Count;
                y -= Vector128<int>.Count;
            }
        }

        while (x > 0 && y > 0 && left[x - 1] == right[y - 1])
        {
            x--;
            y--;
        }

        return x;
    }

    /// <summary>Returns 16 bits per lane, all set when the lanes differ.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetMismatches(Vector128<int> left, Vector128<int> right)
    {
        var matches = Vector128.Equals(left, right);
        return ~Vector128.Narrow(matches, matches).AsUInt64().ToScalar();
    }

    /// <summary>Reads the values from <paramref name="index"/>. The caller checks that the vector is in the span.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Load(ReadOnlySpan<int> values, int index)
    {
        Debug.Assert(index >= 0 && index <= values.Length - Vector128<int>.Count);
        return unsafe(Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(values), (nuint)index));
    }

    /// <summary>Writes the values from <paramref name="index"/>. The caller checks that the vector is in the span.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(Span<int> values, int index, Vector128<int> vector)
    {
        Debug.Assert(index >= 0 && index <= values.Length - Vector128<int>.Count);
        unsafe
        {
            vector.StoreUnsafe(ref MemoryMarshal.GetReference(values), (nuint)index);
        }
    }

    /// <summary>Reads the codes at <paramref name="indexes"/>. The caller checks that they are in the span.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Gather(ReadOnlySpan<int> codes, Vector128<int> indexes)
    {
        unsafe
        {
            ref var first = ref MemoryMarshal.GetReference(codes);
            var lower = indexes.AsUInt64().ToScalar();
            var upper = indexes.AsUInt64().GetElement(1);
            return Vector128.Create(
                Unsafe.Add(ref first, (nuint)(uint)lower),
                Unsafe.Add(ref first, (nuint)(lower >> 32)),
                Unsafe.Add(ref first, (nuint)(uint)upper),
                Unsafe.Add(ref first, (nuint)(upper >> 32)));
        }
    }

    /// <summary>
    /// Finds the first diagonal where the forward search reached or passed the backward search.
    /// The point of index i of the forward search is on the same diagonal as the point of index i - <paramref name="shift"/>
    /// of the backward search.
    /// </summary>
    private static bool TryFindOverlap(ReadOnlySpan<int> forward, FrontRange forwardRange, ReadOnlySpan<int> backward, FrontRange backwardRange, int shift, int diagonal, out SMSRD result)
    {
        var first = Math.Max(forwardRange.First, backwardRange.First + shift);
        var last = Math.Min(forwardRange.Last, backwardRange.Last + shift);
        if (first <= last)
        {
            var forwardPoints = forward[first..(last + 1)];
            var backwardPoints = backward.Slice(first - shift, forwardPoints.Length);
            var i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                while (i <= forwardPoints.Length - Vector128<int>.Count && !Vector128.LessThanOrEqualAny(Load(backwardPoints, i), Load(forwardPoints, i)))
                {
                    i += Vector128<int>.Count;
                }
            }

            for (; i < forwardPoints.Length; i++)
            {
                if (backwardPoints[i] <= forwardPoints[i])
                {
                    var x = forwardPoints[i];
                    result = new SMSRD { X = x, Y = x - diagonal - (2 * (first + i)) };
                    return true;
                }
            }
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Finds, among the points the forward and backward searches reached at step <paramref name="d"/>, the one furthest
    /// from the corner it started from. Any point of the region splits it into two regions whose diffs give a valid diff,
    /// and a point strictly between the corners makes both regions smaller.
    /// </summary>
    private static bool FindFurthestPoint(int leftLength, int rightLength, ReadOnlySpan<int> forward, ReadOnlySpan<int> backward, int d, out SMSRD result)
    {
        var upperSum = leftLength + rightLength;
        var bestProgress = 0;
        result = default;

        // The searches do not clamp the diagonals to the region, so skip the points that fall outside of it
        for (var i = 0; i <= d; i++)
        {
            var x = forward[i + 1];
            var y = x - (-d + (2 * i));
            if (x < 0 || x > leftLength || y < 0 || y > rightLength || x + y >= upperSum)
                continue;

            var progress = x + y;
            if (progress > bestProgress)
            {
                bestProgress = progress;
                result = new SMSRD { X = x, Y = y };
            }
        }

        for (var i = 0; i <= d; i++)
        {
            var x = backward[i + 1];
            var y = x - (leftLength - rightLength - d + (2 * i));
            if (x < 0 || x > leftLength || y < 0 || y > rightLength || x + y <= 0)
                continue;

            var progress = upperSum - (x + y);
            if (progress > bestProgress)
            {
                bestProgress = progress;
                result = new SMSRD { X = x, Y = y };
            }
        }

        return bestProgress > 0;
    }

    private static void LongCommonSubsequence(
        ReadOnlySpan<int> dataLeft,
        Span<bool> leftModified,
        int lowerLeft,
        int upperLeft,
        ReadOnlySpan<int> dataRight,
        Span<bool> rightModified,
        int lowerRight,
        int upperRight,
        Span<int> forward,
        Span<int> backward,
        DiffBudget budget)
    {
        // Recurse on the smaller of the two regions around the split and iterate on the larger one, so the depth stays
        // logarithmic even when the edit cost limit splits the regions close to their corners.
        while (true)
        {
            while (lowerLeft < upperLeft && lowerRight < upperRight && dataLeft[lowerLeft] == dataRight[lowerRight])
            {
                lowerLeft++;
                lowerRight++;
            }

            while (lowerLeft < upperLeft && lowerRight < upperRight && dataLeft[upperLeft - 1] == dataRight[upperRight - 1])
            {
                --upperLeft;
                --upperRight;
            }

            if (lowerLeft == upperLeft || lowerRight == upperRight || !ShortestMiddleSnake(dataLeft[lowerLeft..upperLeft], dataRight[lowerRight..upperRight], forward, backward, budget, out var middle))
            {
                leftModified[lowerLeft..upperLeft].Fill(true);
                rightModified[lowerRight..upperRight].Fill(true);
                return;
            }

            var middleLeft = lowerLeft + middle.X;
            var middleRight = lowerRight + middle.Y;
            var lowerSize = middle.X + middle.Y;
            var upperSize = upperLeft - middleLeft + upperRight - middleRight;
            if (lowerSize <= upperSize)
            {
                LongCommonSubsequence(dataLeft, leftModified, lowerLeft, middleLeft, dataRight, rightModified, lowerRight, middleRight, forward, backward, budget);
                lowerLeft = middleLeft;
                lowerRight = middleRight;
            }
            else
            {
                LongCommonSubsequence(dataLeft, leftModified, middleLeft, upperLeft, dataRight, rightModified, middleRight, upperRight, forward, backward, budget);
                upperLeft = middleLeft;
                upperRight = middleRight;
            }
        }
    }

    private interface IIndexEquality
    {
        bool AreEqual(int x, int y);
    }

    private readonly ref struct CodeEquality(ReadOnlySpan<int> codes) : IIndexEquality
    {
        private readonly ReadOnlySpan<int> _codes = codes;

        public bool AreEqual(int x, int y) => _codes[x] == _codes[y];
    }

    // The common prefix and suffix of the texts have no code, and a run can slide into the suffix
    private readonly ref struct ChunkEquality(ReadOnlySpan<string> chunks, IEqualityComparer<string> comparer) : IIndexEquality
    {
        private readonly ReadOnlySpan<string> _chunks = chunks;
        private readonly IEqualityComparer<string> _comparer = comparer;

        public bool AreEqual(int x, int y) => _comparer.Equals(_chunks[x], _chunks[y]);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct SMSRD
    {
        public int X;
        public int Y;
    }

    /// <summary>The indexes of the first and last points of a search.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FrontRange(int First, int Last)
    {
        /// <summary>Returns the indexes of the points of step <paramref name="d"/>, from <paramref name="firstDiagonal"/>
        /// at index 1, that are on a diagonal between <paramref name="minDiagonal"/> and <paramref name="maxDiagonal"/>.</summary>
        public static FrontRange Create(int firstDiagonal, int d, int minDiagonal, int maxDiagonal)
        {
            var first = firstDiagonal >= minDiagonal ? 0 : (minDiagonal - firstDiagonal + 1) / 2;
            var last = Math.Min(d, (maxDiagonal - firstDiagonal) / 2);
            return new FrontRange(first + 1, last + 1);
        }
    }
}
