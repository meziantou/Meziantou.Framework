using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// What the decoder and the encoder of the coding passes share (T.800, Annex D): the flags of a coefficient, the context
/// tables, and the update of the flags when a coefficient becomes significant.
/// </summary>
/// <remarks>
/// Each coefficient of a code-block has a word of flags: the significance of its eight neighbors, the sign of the four
/// nearest ones, and its own state. A coefficient that becomes significant updates the flags of its neighbors, so that a
/// context is one table lookup. The flags are stored in the order of the passes: stripe by stripe, the four words of a
/// column of a stripe next to each other, with a border of one column on each side and of one stripe above and below.
/// </remarks>
internal static class Jpeg2000Tier1Tables
{
    /// <summary>The sub-band holds horizontally low-pass coefficients: LL and LH.</summary>
    public const int OrientationLowHorizontal = 0;

    /// <summary>The HL sub-band: horizontally high-pass, vertically low-pass.</summary>
    public const int OrientationHighLow = 1;

    /// <summary>The HH sub-band.</summary>
    public const int OrientationHighHigh = 2;

    /// <summary>The largest number of coefficients of a code-block.</summary>
    public const int MaxSamples = 4096;

    /// <summary>
    /// The largest number of flags of a code-block stored stripe by stripe (<see cref="GetStripeFlagCount"/>): at most
    /// (h / 4 + 3) x (w + 2) x 4 = h x w + 2h + 12w + 24 words, with h x w at most 4096 and w and h at most 1024.
    /// </summary>
    public const int MaxFlags = MaxSamples + (2 * 1024) + (12 * 1024) + 24;

    public const uint West = 1u << 0;
    public const uint East = 1u << 1;
    public const uint North = 1u << 2;
    public const uint South = 1u << 3;
    public const uint NorthWest = 1u << 4;
    public const uint NorthEast = 1u << 5;
    public const uint SouthWest = 1u << 6;
    public const uint SouthEast = 1u << 7;

    /// <summary>The significance of the eight neighbors.</summary>
    public const uint NeighborMask = 0xFF;

    /// <summary>The position of the four bits that tell whether the west, east, north and south neighbors are negative.</summary>
    public const int NegativeShift = 8;

    /// <summary>The coefficient is significant.</summary>
    public const uint Significant = 1u << 12;

    /// <summary>The coefficient was coded by the significance propagation pass of the current bit-plane.</summary>
    public const uint Visited = 1u << 13;

    /// <summary>The coefficient was refined by a magnitude refinement pass.</summary>
    public const uint Refined = 1u << 14;

    /// <summary>The first of the five sign contexts (Table D.3).</summary>
    public const int ContextSign = 9;

    /// <summary>The first of the three magnitude refinement contexts (Table D.4).</summary>
    public const int ContextMagnitude = 14;

    /// <summary>The run-length context (D.3.4).</summary>
    public const int ContextRunLength = 17;

    /// <summary>The context of the uniform distribution (D.3.4 and D.5).</summary>
    public const int ContextUniform = 18;

    /// <summary>The number of contexts.</summary>
    public const int ContextCount = 19;

    // Table D.1: the context of a significance decision, by the significance of the eight neighbors
    private static readonly byte[] ZeroCodingContexts = CreateZeroCodingContexts();

    // Tables D.2 and D.3: the context of a sign and the bit it is exclusive-ORed with, by the significance and the sign of
    // the four nearest neighbors
    private static readonly byte[] SignContexts = CreateSignContexts();

    /// <summary>Gets the significance contexts of a sub-band (Table D.1), indexed by the significance of the eight neighbors.</summary>
    public static ReadOnlySpan<byte> GetZeroCodingContexts(int orientation) => ZeroCodingContexts.AsSpan(orientation * 256, 256);

    /// <summary>Gets the sign context of a coefficient (Table D.3): the context in the seven low bits, the bit the sign is exclusive-ORed with in the high one.</summary>
    public static byte GetSignContext(uint flags) => SignContexts[(int)((flags & 0x0F) | ((flags >> (NegativeShift - 4)) & 0xF0))];

    /// <summary>Sets the contexts to their initial states (Table D.7): the state 0 with 0 as the more probable symbol, but for three of them.</summary>
    public static void ResetContexts(Span<byte> contexts)
    {
        contexts.Clear();
        contexts[0] = Jpeg2000MqTables.ZeroNeighborState << 1;
        contexts[ContextRunLength] = Jpeg2000MqTables.RunLengthState << 1;
        contexts[ContextUniform] = Jpeg2000MqTables.UniformState << 1;
    }

    /// <summary>Gets the number of words of a stripe of a code-block whose flags are stored stripe by stripe: four per column, with a column of border on each side.</summary>
    /// <param name="width">The width of the code-block.</param>
    public static int GetStripeStride(int width) => (width + 2) * 4;

    /// <summary>Gets the number of words of the flags of a code-block stored stripe by stripe, with a stripe of border above and below.</summary>
    /// <param name="width">The width of the code-block.</param>
    /// <param name="height">The height of the code-block.</param>
    public static int GetStripeFlagCount(int width, int height) => (((height + 3) / 4) + 2) * GetStripeStride(width);

    /// <summary>
    /// Checks the invariants of the unchecked accesses of a coding pass, once per pass: the flags, the coefficients and the
    /// contexts hold the code-block and its border. The accesses of the columns (<see cref="AssertColumnWithinBorder"/>)
    /// follow from them and from the bounds of the loops.
    /// </summary>
    /// <param name="flagCount">The number of flags passed to the pass.</param>
    /// <param name="sampleCount">The number of coefficients passed to the pass.</param>
    /// <param name="width">The width of the code-block.</param>
    /// <param name="height">The height of the code-block.</param>
    /// <param name="contextCount">The number of contexts.</param>
    /// <param name="zeroCodingCount">The number of entries of the significance contexts of the sub-band, or 256 when the pass does not use them.</param>
    /// <exception cref="InvalidOperationException">A buffer does not hold the code-block.</exception>
    public static void CheckPassBuffers(int flagCount, int sampleCount, int width, int height, int contextCount, int zeroCodingCount)
    {
        if (width < 0 || height < 0 || width * height > MaxSamples || flagCount < GetStripeFlagCount(width, height) || sampleCount < width * height || contextCount != ContextCount || zeroCodingCount != 256)
            throw new InvalidOperationException("The buffers of the coding pass do not hold the code-block.");
    }

    /// <summary>
    /// Checks that the words a pass reads and <see cref="SetSignificant"/> writes around a column of a stripe are within the
    /// flags (debug builds only): the column is in the code-block, so the border columns and stripes hold its neighbors.
    /// </summary>
    /// <param name="flagCount">The number of flags of the code-block (<see cref="GetStripeFlagCount"/>).</param>
    /// <param name="stripeStride">The number of words of a stripe (<see cref="GetStripeStride"/>).</param>
    /// <param name="column">The index of the flags of the first row of the column.</param>
    [Conditional("DEBUG")]
    public static void AssertColumnWithinBorder(int flagCount, int stripeStride, int column)
    {
        // The north-west neighbor of the first row is the furthest word before the column, the south-east neighbor of the
        // last row the furthest one after it
        Debug.Assert(column - stripeStride - 1 >= 0);
        Debug.Assert(column + stripeStride + 4 < flagCount);
    }

    /// <summary>Determines whether a column of a stripe has an insignificant coefficient with a significant neighbor: a coefficient that the significance propagation pass codes.</summary>
    /// <param name="column">The flags of the first row of the column, in the flags of the code-block stored stripe by stripe.</param>
    /// <remarks>The rows of a last stripe of fewer than four rows are tested too: they may be reported as candidates, never hide one.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasSignificanceCandidate(ref uint column)
    {
        // In each word, the bit 8 of (neighbors + 0xFF) is set when a neighbor is significant, and the significance of the
        // coefficient (the bit 12) is shifted to the bit 8
        const ulong Neighbors = 0x000000FF_000000FFUL;
        const ulong Candidate = 0x00000100_00000100UL;
        var (low, high) = ReadColumn(ref column);
        var candidates = (((low & Neighbors) + Neighbors) & ~(low >> 4)) | (((high & Neighbors) + Neighbors) & ~(high >> 4));
        return (candidates & Candidate) != 0;
    }

    /// <summary>Determines whether a column of a stripe has a coefficient that was significant before the current bit-plane: a coefficient that the magnitude refinement pass codes.</summary>
    /// <param name="column">The flags of the first row of the column, in the flags of the code-block stored stripe by stripe.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasRefinementCandidate(ref uint column)
    {
        // Significant (the bit 12) and not visited (the bit 13), shifted to the bit 0 of each word
        const ulong Candidate = 0x00000001_00000001UL;
        var (low, high) = ReadColumn(ref column);
        var candidates = ((low >> 12) & ~(low >> 13)) | ((high >> 12) & ~(high >> 13));
        return (candidates & Candidate) != 0;
    }

    /// <summary>Determines whether a column of a stripe has an insignificant coefficient that the significance propagation pass did not code: a coefficient that the cleanup pass codes.</summary>
    /// <param name="column">The flags of the first row of the column, in the flags of the code-block stored stripe by stripe.</param>
    /// <remarks>The rows of a last stripe of fewer than four rows are tested too: they may be reported as candidates, never hide one.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasCleanupCandidate(ref uint column)
    {
        // Neither significant (the bit 12) nor visited (the bit 13), shifted to the bit 0 of each word
        const ulong Candidate = 0x00000001_00000001UL;
        var (low, high) = ReadColumn(ref column);
        var candidates = ~((low >> 12) | (low >> 13)) | ~((high >> 12) | (high >> 13));
        return (candidates & Candidate) != 0;
    }

    /// <summary>Determines whether the four coefficients of a column of a stripe are insignificant, were not coded by the significance propagation pass and have no significant neighbor: the run-length mode of the cleanup pass (D.3.4).</summary>
    /// <param name="column">The flags of the first row of the column, in the flags of the code-block stored stripe by stripe.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsRunLengthColumn(ref uint column)
    {
        const ulong Mask = (Significant | Visited | NeighborMask) * 0x00000001_00000001UL;
        var (low, high) = ReadColumn(ref column);
        return ((low | high) & Mask) == 0;
    }

    /// <summary>Clears the state "coded by the significance propagation pass" of the four coefficients of a column of a stripe.</summary>
    /// <param name="column">The flags of the first row of the column, in the flags of the code-block stored stripe by stripe.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ClearVisited(ref uint column)
    {
        ref var second = ref unsafe(Unsafe.Add(ref column, 1));
        ref var third = ref unsafe(Unsafe.Add(ref column, 2));
        ref var fourth = ref unsafe(Unsafe.Add(ref column, 3));
        column &= ~Visited;
        second &= ~Visited;
        third &= ~Visited;
        fourth &= ~Visited;
    }

    /// <summary>Records that a coefficient became significant, in its flags and in those of its neighbors.</summary>
    /// <param name="flag">The flags of the coefficient, in the flags of the code-block stored stripe by stripe.</param>
    /// <param name="row">The row of the coefficient in its stripe, 0 to 3.</param>
    /// <param name="stripeStride">The number of words of a stripe (<see cref="GetStripeStride"/>).</param>
    /// <param name="negative">Whether the coefficient is negative.</param>
    /// <param name="updateNorth">
    /// <see langword="false"/> for a coefficient of the first row of a stripe when the contexts are vertically causal (D.7):
    /// the coefficients of the stripe above ignore it.
    /// </param>
    /// <remarks>
    /// The neighbors are addressed relative to <paramref name="flag"/>, up to <paramref name="stripeStride"/> + 1 words before
    /// it and <paramref name="stripeStride"/> + 4 words after it: the caller checks that the column of the coefficient is in
    /// the code-block (<see cref="AssertColumnWithinBorder"/>), whose border columns and stripes hold every neighbor.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetSignificant(ref uint flag, int row, int stripeStride, bool negative, bool updateNorth)
    {
        Debug.Assert((uint)row < 4);
        var sign = negative ? 1u : 0u;
        ref var west = ref unsafe(Unsafe.Add(ref flag, -4));
        ref var east = ref unsafe(Unsafe.Add(ref flag, 4));
        flag |= Significant;
        west |= East | (sign << (NegativeShift + 1));
        east |= West | (sign << NegativeShift);

        // The coefficient below the last row of a stripe is in the next stripe, the one above the first row in the previous
        // stripe
        ref var south = ref unsafe(Unsafe.Add(ref flag, row == 3 ? stripeStride - 3 : 1));
        ref var southWest = ref unsafe(Unsafe.Add(ref south, -4));
        ref var southEast = ref unsafe(Unsafe.Add(ref south, 4));
        south |= North | (sign << (NegativeShift + 2));
        southWest |= NorthEast;
        southEast |= NorthWest;
        if (!updateNorth)
            return;

        ref var north = ref unsafe(Unsafe.Add(ref flag, row == 0 ? 3 - stripeStride : -1));
        ref var northWest = ref unsafe(Unsafe.Add(ref north, -4));
        ref var northEast = ref unsafe(Unsafe.Add(ref north, 4));
        north |= South | (sign << (NegativeShift + 3));
        northWest |= SouthEast;
        northEast |= SouthWest;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (ulong Low, ulong High) ReadColumn(ref uint column)
    {
        // The rows 0 and 1 in the low and high halves of the first word, the rows 2 and 3 in the second one
        return (column | ((ulong)unsafe(Unsafe.Add(ref column, 1)) << 32), unsafe(Unsafe.Add(ref column, 2)) | ((ulong)unsafe(Unsafe.Add(ref column, 3)) << 32));
    }

    private static byte[] CreateZeroCodingContexts()
    {
        var table = new byte[3 * 256];
        for (var mask = 0u; mask < 256; mask++)
        {
            var horizontal = Count(mask, West) + Count(mask, East);
            var vertical = Count(mask, North) + Count(mask, South);
            var diagonal = Count(mask, NorthWest) + Count(mask, NorthEast) + Count(mask, SouthWest) + Count(mask, SouthEast);
            table[(OrientationLowHorizontal * 256) + mask] = (byte)GetLowPassContext(horizontal, vertical, diagonal);
            table[(OrientationHighLow * 256) + mask] = (byte)GetLowPassContext(vertical, horizontal, diagonal);
            table[(OrientationHighHigh * 256) + mask] = (byte)GetDiagonalContext(horizontal + vertical, diagonal);
        }

        return table;

        static int Count(uint mask, uint bit) => (mask & bit) != 0 ? 1 : 0;

        // The columns "LL and LH sub-bands" of Table D.1; the HL sub-band exchanges the horizontal and vertical neighbors
        static int GetLowPassContext(int horizontal, int vertical, int diagonal) => horizontal switch
        {
            2 => 8,
            1 => vertical >= 1 ? 7 : diagonal >= 1 ? 6 : 5,
            _ => vertical switch
            {
                2 => 4,
                1 => 3,
                _ => diagonal >= 2 ? 2 : diagonal,
            },
        };

        // The column "HH sub-band" of Table D.1
        static int GetDiagonalContext(int nearest, int diagonal) => diagonal switch
        {
            >= 3 => 8,
            2 => nearest >= 1 ? 7 : 6,
            1 => nearest >= 2 ? 5 : nearest == 1 ? 4 : 3,
            _ => nearest >= 2 ? 2 : nearest,
        };
    }

    private static byte[] CreateSignContexts()
    {
        // The index holds the significance of the west, east, north and south neighbors, then their signs
        var table = new byte[256];
        for (var index = 0; index < 256; index++)
        {
            var horizontal = Math.Clamp(Contribution(index, 0) + Contribution(index, 1), -1, 1);
            var vertical = Math.Clamp(Contribution(index, 2) + Contribution(index, 3), -1, 1);

            // Table D.3: the context depends on the magnitudes of the contributions, the exclusive-OR bit on their signs
            var flip = horizontal < 0 || (horizontal == 0 && vertical < 0);
            if (flip)
            {
                horizontal = -horizontal;
                vertical = -vertical;
            }

            var context = horizontal == 1 ? ContextSign + 3 + vertical : ContextSign + (vertical == 0 ? 0 : 1);
            table[index] = (byte)(context | (flip ? 0x80 : 0));
        }

        return table;

        // Table D.2: a significant neighbor contributes 1 when it is positive and -1 when it is negative
        static int Contribution(int index, int neighbor)
        {
            if ((index & (1 << neighbor)) == 0)
                return 0;

            return (index & (1 << (neighbor + 4))) != 0 ? -1 : 1;
        }
    }
}
