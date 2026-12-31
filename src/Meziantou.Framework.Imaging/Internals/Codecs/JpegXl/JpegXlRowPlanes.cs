namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The samples of the three color channels of some rows of groups of a VarDCT frame, before its restoration filters: a ring of
/// rows of groups, in which a row of groups replaces the one that is <see cref="SlotCount"/> rows above it.
/// </summary>
internal sealed class JpegXlRowPlanes : IDisposable
{
    /// <summary>The number of rows of samples of a row of groups.</summary>
    public const int RowsPerGroup = JpegXlCoefficientContexts.GroupBlocks * 8;

    // Three channels for each slot. They are arrays of their own: those of most images are small enough for the pool to keep them
    private readonly Av1PooledArray<float>?[] _planes;

    /// <param name="stride">The number of samples of a row, a multiple of 8 that covers the frame.</param>
    /// <param name="slotCount">The number of rows of groups.</param>
    /// <param name="scope">The scope of the samples.</param>
    public JpegXlRowPlanes(int stride, int slotCount, AllocationScope scope)
    {
        Stride = stride;
        SlotCount = slotCount;
        _planes = new Av1PooledArray<float>?[3 * slotCount];
        try
        {
            for (var i = 0; i < _planes.Length; i++)
            {
                _planes[i] = Av1PooledArray<float>.Rent(scope, (long)stride * RowsPerGroup, clear: false);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the distance between two rows.</summary>
    public int Stride { get; }

    /// <summary>Gets the number of rows of groups that are kept.</summary>
    public int SlotCount { get; }

    /// <summary>Gets the samples of a channel (X, Y, B) of a row of groups, in rows of <see cref="Stride"/> values.</summary>
    public Span<float> GetGroupRow(int channel, int groupRow) => _planes[(groupRow % SlotCount * 3) + channel]!.Span;

    /// <summary>Gets the first samples of a row of a channel; the row of groups that holds it was not replaced.</summary>
    public ReadOnlySpan<float> GetRow(int channel, int y, int width) => GetGroupRow(channel, y / RowsPerGroup).Slice(y % RowsPerGroup * Stride, width);

    public void Dispose()
    {
        for (var i = 0; i < _planes.Length; i++)
        {
            _planes[i]?.Dispose();
            _planes[i] = null;
        }
    }
}
