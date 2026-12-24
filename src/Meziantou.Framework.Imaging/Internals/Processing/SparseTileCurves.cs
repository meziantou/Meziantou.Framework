using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The mappings of small tiles of 16-bit samples of an adaptive equalization, evaluated level by level: they are the ones of
/// <see cref="ToneCurveMapper.BuildTileTable"/>, whose tables of 65,536 levels take much longer to compute than the few levels
/// that the pixels around a small tile look up.
/// </summary>
/// <remarks>
/// A tile keeps its levels in increasing order, each with the number of samples of its bin up to that level, and the clipped
/// bins. With at most <see cref="MaxSampleCount"/> samples in a tile, every product fits in 64 bits.
/// </remarks>
internal sealed class SparseTileCurves : IDisposable
{
    /// <summary>The largest number of samples of a tile. Above it, a whole table costs less than the lookups.</summary>
    public const int MaxSampleCount = 2048;

    private const int LevelsPerBin = 65536 / ToneCurveMapper.ClipBinCount;

    private readonly int _capacity;
    private PooledBuffer? _bins;
    private PooledBuffer? _levels;

    /// <summary>Rents the memory of the mappings.</summary>
    /// <param name="scope">The scope charged for the memory.</param>
    /// <param name="count">The number of mappings kept at the same time.</param>
    /// <param name="capacity">The largest number of samples of a mapping, up to <see cref="MaxSampleCount"/>.</param>
    /// <exception cref="ImageResourceLimitException">The memory exceeds the allocation limit.</exception>
    public SparseTileCurves(AllocationScope scope, int count, int capacity)
    {
        _capacity = capacity;
        try
        {
            _bins = ResampleWeights.Rent<Bin>(scope, (long)count * ToneCurveMapper.ClipBinCount);
            _levels = ResampleWeights.Rent<Level>(scope, (long)count * capacity);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Computes the mapping <paramref name="index"/> from the samples of a tile, which are sorted.</summary>
    public void Build(int index, Span<ushort> samples, double clipLimit)
    {
        samples.Sort();
        var bins = GetBins(index);
        var levels = GetLevels(index);
        Span<long> clipped = stackalloc long[ToneCurveMapper.ClipBinCount];
        var position = 0;
        var levelCount = 0;
        for (var i = 0; i < bins.Length; i++)
        {
            var first = levelCount;
            var start = position;
            while (position < samples.Length && samples[position] / LevelsPerBin == i)
            {
                var value = samples[position];
                do
                {
                    position++;
                }
                while (position < samples.Length && samples[position] == value);

                levels[levelCount++] = new Level(value, (ushort)(position - start));
            }

            clipped[i] = position - start;
            bins[i] = new Bin { FirstLevel = first, LevelCount = levelCount - first, Count = position - start };
        }

        var limit = ToneCurveMapper.ClipHistogram(clipped, samples.Length, clipLimit);
        var before = 0;
        for (var i = 0; i < bins.Length; i++)
        {
            ref var bin = ref bins[i];
            bin.Total = samples.Length;
            bin.Before = before;
            bin.Kept = (int)Math.Min(bin.Count, limit);
            bin.Added = (int)clipped[i] - bin.Kept;
            before += (int)clipped[i];
        }
    }

    /// <summary>Gets the level that the mapping <paramref name="index"/> gives to a level: the level itself for a tile without sample.</summary>
    public ushort Map(int index, int level)
    {
        ref readonly var bin = ref GetBins(index)[level / LevelsPerBin];
        if (bin.Total == 0)
            return (ushort)level;

        // The number of samples of the bin up to the level
        var levels = GetLevels(index).Slice(bin.FirstLevel, bin.LevelCount);
        var low = 0;
        var high = levels.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (levels[middle].Value <= level)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var fine = low == 0 ? 0 : levels[low - 1].Count;

        // In the units of ToneCurveMapper.BuildTileTable
        var count = (ulong)Math.Max(bin.Count, 1);
        var unit = count * LevelsPerBin;
        var numerator = ((ulong)bin.Before * unit) + ((ulong)bin.Kept * LevelsPerBin * (ulong)fine) + ((ulong)bin.Added * count * (ulong)((level % LevelsPerBin) + 1));
        var denominator = (ulong)bin.Total * unit;
        return (ushort)(((numerator * ushort.MaxValue * 2) + denominator) / (denominator * 2));
    }

    public void Dispose()
    {
        _bins?.Dispose();
        _bins = null;
        _levels?.Dispose();
        _levels = null;
    }

    private Span<Bin> GetBins(int index)
        => unsafe(MemoryMarshal.Cast<byte, Bin>((_bins ?? throw new ObjectDisposedException(nameof(SparseTileCurves))).Span)).Slice(index * ToneCurveMapper.ClipBinCount, ToneCurveMapper.ClipBinCount);

    private Span<Level> GetLevels(int index)
        => unsafe(MemoryMarshal.Cast<byte, Level>((_levels ?? throw new ObjectDisposedException(nameof(SparseTileCurves))).Span)).Slice(index * _capacity, _capacity);

    /// <summary>A level present in a tile, and the number of samples of its bin up to it.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Level(ushort Value, ushort Count);

    /// <summary>A bin of the clipped histogram of a tile.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Bin
    {
        /// <summary>The number of samples of the tile.</summary>
        public int Total;

        /// <summary>The number of samples of the previous bins, after the clip.</summary>
        public int Before;

        /// <summary>The number of samples of the bin, before the clip.</summary>
        public int Count;

        /// <summary>The number of samples the bin keeps after the clip, spread like its levels.</summary>
        public int Kept;

        /// <summary>The number of samples the bin gets from the excess, spread evenly.</summary>
        public int Added;

        /// <summary>The index of the first level of the bin.</summary>
        public int FirstLevel;

        /// <summary>The number of levels of the bin.</summary>
        public int LevelCount;
    }
}
