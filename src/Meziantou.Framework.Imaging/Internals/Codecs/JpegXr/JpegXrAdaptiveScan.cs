namespace Meziantou.Framework.Imaging.Internals;

/// <summary>A scan order of the coefficients of a block that moves the frequent ones to its start (ITU-T T.832 clause 8.13).</summary>
internal sealed class JpegXrAdaptiveScan
{
    private readonly int[] _totals = new int[16];
    private readonly byte[] _order = new byte[16];

    /// <summary>Starts a tile.</summary>
    /// <param name="scan">The initial order.</param>
    /// <param name="positions">The position of each coefficient, or an empty span when it is its index.</param>
    public void Reset(ReadOnlySpan<byte> scan, ReadOnlySpan<byte> positions)
    {
        for (var i = 0; i < 16; i++)
        {
            _order[i] = positions.IsEmpty ? scan[i] : positions[scan[i]];
        }
    }

    public void ResetTotals()
    {
        _totals[0] = int.MaxValue;
        for (var i = 1; i < 16; i++)
        {
            _totals[i] = 34 - (2 * i);
        }
    }

    /// <summary>Gets the position of the coefficient at an index of the scan.</summary>
    public int Get(int index) => _order[index];

    /// <summary>Gets the position of the coefficient at an index of the scan, from 1 to 15, and counts it.</summary>
    public int Next(int index)
    {
        var totals = _totals;
        var order = _order;
        int position = order[index];
        var total = ++totals[index];
        if (total > totals[index - 1])
        {
            (totals[index], totals[index - 1]) = (totals[index - 1], total);
            (order[index], order[index - 1]) = (order[index - 1], order[index]);
        }

        return position;
    }
}
