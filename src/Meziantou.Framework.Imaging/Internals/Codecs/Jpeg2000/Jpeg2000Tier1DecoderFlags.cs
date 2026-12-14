using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The flags that <see cref="Jpeg2000Tier1Decoder"/> keeps for the coefficients of a code-block: one 64-bit word per column of a stripe.</summary>
/// <remarks>
/// <para>
/// A word describes the four coefficients of a column of a stripe and everything around them, three bits per row (the west
/// column, the column itself, the east column) from the row above the stripe to the one below it. The bits 0 to 17 are the
/// significance of these 18 coefficients, and the bits 32 to 49 whether they are significant and negative. The state of the
/// four coefficients themselves is three bits apart too: coded by the significance propagation pass of the bit-plane (from
/// the bit 20), refined (from the bit 21).
/// </para>
/// <para>
/// A word shifted right by three times a row has thus, at fixed positions, what the row needs (its window): the
/// significance of its neighbors in the bits 0 to 8, its own one in the bit 4.
/// </para>
/// <para>The words are stored stripe by stripe, with a border of one column on each side and of one stripe above and below.</para>
/// </remarks>
internal static class Jpeg2000Tier1DecoderFlags
{
    /// <summary>The largest number of words: at most (h / 4 + 3) x (w + 2) = h x w / 4 + h / 2 + 3w + 6, with h x w at most 4096 and w and h at most 1024.</summary>
    public const int MaxCount = (Jpeg2000Tier1Tables.MaxSamples / 4) + (1024 / 2) + (3 * 1024) + 6;

    /// <summary>The number of values of the significance bits of a window.</summary>
    public const int WindowCount = 512;

    /// <summary>In a window, the significance of the eight neighbors.</summary>
    public const ulong NeighborMask = 0x1EF;

    /// <summary>In a window, the coefficient was coded by the significance propagation pass of the current bit-plane.</summary>
    public const ulong Visited = 1UL << 20;

    /// <summary>In a window, the coefficient was refined by a magnitude refinement pass.</summary>
    public const ulong Refined = 1UL << 21;

    /// <summary>The bit of the first row in a set of rows: the bit of a row is three times its number.</summary>
    public const ulong FirstRow = 1;

    /// <summary>The set of the four rows of a stripe.</summary>
    public const ulong AllRows = FirstRow | (FirstRow << 3) | (FirstRow << 6) | (FirstRow << 9);

    private const int SignificantShift = 4;
    private const int VisitedShift = 20;
    private const int NegativeShift = 32;
    private const ulong SignificanceMask = 0x3FFFF;

    // Table D.1, by the significance bits of a window
    private static readonly byte[] ZeroCodingContexts = CreateZeroCodingContexts();

    // Tables D.2 and D.3, by the significance (the odd bits) and the sign (the even bits) of the north, west, east and south
    // neighbors
    private static readonly byte[] SignContexts = CreateSignContexts();

    /// <summary>Gets the significance contexts of a sub-band (Table D.1), indexed by the bits of a window in <see cref="NeighborMask"/>.</summary>
    public static ReadOnlySpan<byte> GetZeroCodingContexts(int orientation) => ZeroCodingContexts.AsSpan(orientation * WindowCount, WindowCount);

    /// <summary>Gets the sign context of a coefficient (Table D.3): the context in the seven low bits, the bit the sign is exclusive-ORed with in the high one.</summary>
    /// <param name="window">The window of the coefficient.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte GetSignContext(ulong window) => SignContexts[(byte)((window & 0xAA) | ((window >> (NegativeShift + 1)) & 0x55))];

    /// <summary>Gets the number of words of a stripe, with a column of border on each side.</summary>
    public static int GetStride(int width) => width + 2;

    /// <summary>Gets the number of words of a code-block, with a stripe of border above and below.</summary>
    public static int GetCount(int width, int height) => (((height + 3) / 4) + 2) * GetStride(width);

    /// <summary>Gets the set of the rows of a stripe that are in the code-block.</summary>
    /// <param name="rows">The number of rows from the first one of the stripe to the end of the code-block, at least 1.</param>
    public static ulong GetRowMask(int rows) => rows >= 4 ? AllRows : AllRows & ((1UL << (3 * rows)) - 1);

    /// <summary>Gets the number of a row from its position in a set of rows (0, 3, 6 or 9).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetRow(int position) => (position * 11) >> 5;

    /// <summary>Gets the rows whose coefficient is insignificant.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetInsignificant(ulong column) => ~(column >> SignificantShift) & AllRows;

    /// <summary>Gets the rows whose coefficient is insignificant and has a significant neighbor: the ones that the significance propagation pass codes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetSignificanceCandidates(ulong column)
    {
        // A row has a significant coefficient, then a row or the ones above and below it do
        var rows = column | (column >> 1) | (column >> 2);
        return (rows | (rows >> 3) | (rows >> 6)) & GetInsignificant(column);
    }

    /// <summary>Gets the rows whose coefficient was significant before the current bit-plane: the ones that the magnitude refinement pass codes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetRefinementCandidates(ulong column) => (column >> SignificantShift) & ~(column >> VisitedShift) & AllRows;

    /// <summary>Gets the rows whose coefficient is insignificant and was not coded by the significance propagation pass: the ones that the cleanup pass codes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetCleanupCandidates(ulong column) => ~((column >> SignificantShift) | (column >> VisitedShift)) & AllRows;

    /// <summary>Determines whether the four coefficients are insignificant, were not coded by the significance propagation pass and have no significant neighbor: the run-length mode of the cleanup pass (D.3.4).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsRunLengthColumn(ulong column) => (column & (SignificanceMask | (AllRows * Visited))) == 0;

    /// <summary>Records that a coefficient became significant, in the words of the columns and stripes around it.</summary>
    /// <param name="column">The word of its column: its neighbors are written, not itself.</param>
    /// <param name="value">The value of the word of its column.</param>
    /// <param name="row">The position of its row in a set of rows (0, 3, 6 or 9).</param>
    /// <param name="stride">The number of words of a stripe (<see cref="GetStride"/>).</param>
    /// <param name="negative">1 for a negative coefficient, 0 for a positive one.</param>
    /// <param name="isVerticallyCausal">Whether the contexts are vertically causal (D.7): the coefficients of the stripe above ignore this one.</param>
    /// <returns>The new value of the word of its column.</returns>
    /// <remarks>The caller checks that the column is in the code-block: the border holds every neighbor.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong SetSignificant(ref ulong column, ulong value, int row, int stride, uint negative, bool isVerticallyCausal)
    {
        // The coefficient is in the east column of the word before its own, and in the west column of the next one
        var bits = 1 | ((ulong)negative << NegativeShift);
        ref var west = ref unsafe(Unsafe.Add(ref column, -1));
        ref var east = ref unsafe(Unsafe.Add(ref column, 1));
        west |= bits << (row + 5);
        east |= bits << (row + 3);
        if (row == 0)
        {
            // The row below the stripe above
            if (!isVerticallyCausal)
            {
                ref var north = ref unsafe(Unsafe.Add(ref column, -stride));
                ref var northWest = ref unsafe(Unsafe.Add(ref north, -1));
                ref var northEast = ref unsafe(Unsafe.Add(ref north, 1));
                northWest |= bits << 17;
                north |= bits << 16;
                northEast |= bits << 15;
            }
        }
        else if (row == 9)
        {
            // The row above the stripe below
            ref var south = ref unsafe(Unsafe.Add(ref column, stride));
            ref var southWest = ref unsafe(Unsafe.Add(ref south, -1));
            ref var southEast = ref unsafe(Unsafe.Add(ref south, 1));
            southWest |= bits << 2;
            south |= bits << 1;
            southEast |= bits;
        }

        return value | (bits << (row + SignificantShift));
    }

    private static byte[] CreateZeroCodingContexts()
    {
        var table = new byte[3 * WindowCount];
        for (var orientation = 0; orientation < 3; orientation++)
        {
            var contexts = Jpeg2000Tier1Tables.GetZeroCodingContexts(orientation);
            for (var window = 0; window < WindowCount; window++)
            {
                var neighbors = Select(window, 0, Jpeg2000Tier1Tables.NorthWest) | Select(window, 1, Jpeg2000Tier1Tables.North) | Select(window, 2, Jpeg2000Tier1Tables.NorthEast)
                    | Select(window, 3, Jpeg2000Tier1Tables.West) | Select(window, 5, Jpeg2000Tier1Tables.East)
                    | Select(window, 6, Jpeg2000Tier1Tables.SouthWest) | Select(window, 7, Jpeg2000Tier1Tables.South) | Select(window, 8, Jpeg2000Tier1Tables.SouthEast);
                table[(orientation * WindowCount) + window] = contexts[(int)neighbors];
            }
        }

        return table;
    }

    private static byte[] CreateSignContexts()
    {
        var table = new byte[256];
        for (var index = 0; index < table.Length; index++)
        {
            var flags = Select(index, 1, Jpeg2000Tier1Tables.North) | Select(index, 3, Jpeg2000Tier1Tables.West) | Select(index, 5, Jpeg2000Tier1Tables.East) | Select(index, 7, Jpeg2000Tier1Tables.South);
            var signs = Select(index, 0, Jpeg2000Tier1Tables.North) | Select(index, 2, Jpeg2000Tier1Tables.West) | Select(index, 4, Jpeg2000Tier1Tables.East) | Select(index, 6, Jpeg2000Tier1Tables.South);
            table[index] = Jpeg2000Tier1Tables.GetSignContext(flags | (signs << Jpeg2000Tier1Tables.NegativeShift));
        }

        return table;
    }

    private static uint Select(int value, int bit, uint flag) => ((value >> bit) & 1) != 0 ? flag : 0;
}
