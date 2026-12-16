using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The in-place median filter of <see cref="ImageProcessingExtensions.MedianBlur(Image, int, ConvolutionEdgeMode, CancellationToken)"/>
/// and the percentile filter of <see cref="ImageProcessingExtensions.PercentileFilter(Image, int, double, ConvolutionEdgeMode, CancellationToken)"/>:
/// every sample becomes the value of rank <see cref="MedianPlan.Rank"/> of the same sample of the <c>n^2</c> pixels of the
/// square of side <c>n = 2 r + 1</c> around it (<c>(n^2 - 1) / 2</c> for the median: one of them, so nothing is computed or
/// rounded).
/// </summary>
/// <remarks>
/// <para>
/// Samples are compared through keys whose unsigned order is the order of the samples (<see cref="ToKey"/>): integer
/// samples are their own keys, and floating-point samples their bits reordered, with every number that is not a number
/// above the positive infinity.
/// </para>
/// <para>
/// Keys are counted in one histogram per sample of a pixel, as a tree of 16 counters per level of 4 bits (2 levels for
/// 8-bit samples, 4 for 16-bit ones): adding or removing a key updates one counter per level, and the median is found by
/// walking down the tree, at most 16 counters per level. The window moves along the rows in alternate directions and
/// steps down at their ends, so that every step removes and adds one row or one column of the window: the time per sample
/// grows with the radius, not with its square.
/// </para>
/// <para>
/// 32-bit keys (<see cref="RgbaFloat"/>) are counted in two such trees of 16 bits. The first one counts the high 16 bits
/// of every key of the window, which gives the group of keys the median is in and its rank in the group. The second one
/// counts the low 16 bits of the keys of one group only (the <c>active</c> group of the sample), which gives the median.
/// When the median moves to another group, the second tree is rebuilt from the keys of the window: that costs the square
/// of the radius, but only when the median changes groups (65,536 keys per group: for numbers between 0.5 and 1, a group
/// spans 1/256).
/// </para>
/// <para>
/// Before that, the 32-bit keys of a frame with at most 65,536 distinct keys (samples converted from 8-bit, 16-bit or
/// half-precision ones), the key of zero samples included, are replaced by their ranks among them (<see cref="RankKeys"/>):
/// the ranks keep the order of the keys, so the trees of 16 bits (of 8 bits for at most 256 keys) select the rank of the
/// key the two trees select, which a table turns back into that key, without any rebuild.
/// </para>
/// <para>
/// A window of 9 keys (a radius of 1) is selected by a network of minimums and maximums instead
/// (<see cref="SelectRow"/>), for many samples at a time in vectors: the keys have the size of the samples, and the 9 keys
/// of a sample are at the same index of the 3 rows, shifted by 0, 1 and 2 pixels. The median of a window of 25 keys (a
/// radius of 2) is selected the same way (<see cref="SelectMedian25"/>), its columns being sorted once for the 5 windows
/// that read them. A network only selects one of the keys, so it gives the key the histograms give.
/// </para>
/// <para>
/// The other windows of 8-bit keys up to a radius of 10 (15 with vectors of 256 bits or more) are selected a bit at a
/// time, from the highest one, for many samples at a time in vectors of bytes (<see cref="SelectBits"/>): a bit of the
/// key of rank <c>r</c> is set when at most <c>r</c> keys of the window are below the bits selected so far with that
/// bit set. That compares every key of the window 8 times, which costs the square of the radius, but 16 to 64 samples
/// at a time and without any memory but the rows. 16-bit keys (integer and half-precision samples) are selected the
/// same way, 16 times, 8 to 32 samples at a time, up to a radius of 4 to 10 that grows with the width of the vectors
/// (<see cref="MedianPlan.UsesSortingNetwork"/>).
/// </para>
/// <para>
/// The frame is rewritten in place, band by band, with the ring and the halos of the convolution
/// (<see cref="Convolver"/>): every window reads original pixels, whatever the number of bands, and the median does not
/// depend on the order the keys are counted in. Cancellation is observed between rows.
/// </para>
/// </remarks>
internal static class MedianFilter
{
    public static void Apply<TPixel>(scoped in PixelLease lease, MedianPlan plan, CancellationToken cancellationToken)
        where TPixel : unmanaged
    {
        var storage = lease.Storage;
        if (Unsafe.SizeOf<TPixel>() != storage.BytesPerPixel)
            throw new InvalidOperationException($"The pixel type '{typeof(TPixel).Name}' does not match the storage pixel size.");

        if (storage.Width != plan.Size.Width || storage.Height != plan.Size.Height)
            throw new InvalidOperationException("The storage does not have the size the median filter was prepared for.");

        if (typeof(TPixel) == typeof(Rgba64) || typeof(TPixel) == typeof(Gray16) || typeof(TPixel) == typeof(Rgb48))
        {
            Apply<ushort>(storage, plan, cancellationToken);
        }
        else if (typeof(TPixel) == typeof(Rgba32) || typeof(TPixel) == typeof(Bgra32) || typeof(TPixel) == typeof(Rgb24) || typeof(TPixel) == typeof(Gray8))
        {
            Apply<byte>(storage, plan, cancellationToken);
        }
        else if (typeof(TPixel) == typeof(RgbaFloat))
        {
            Apply<float>(storage, plan, cancellationToken);
        }
        else if (typeof(TPixel) == typeof(RgbaHalf))
        {
            Apply<Half>(storage, plan, cancellationToken);
        }
        else
        {
            throw new NotSupportedException($"The pixel type '{typeof(TPixel).Name}' is not supported.");
        }
    }

    /// <summary>
    /// Gets the key of a sample: the sample itself for <see cref="byte"/> and <see cref="ushort"/>; for <see cref="Half"/>
    /// and <see cref="float"/>, the bits with the sign bit set for positive numbers and all the bits inverted for negative
    /// ones, a number that is not a number being made positive first (so it sorts above the positive infinity, and comes
    /// back positive).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint ToKey<TSample>(TSample sample)
        where TSample : unmanaged
    {
        if (typeof(TSample) == typeof(byte))
            return unsafe(Unsafe.BitCast<TSample, byte>(sample));

        if (typeof(TSample) == typeof(ushort))
            return unsafe(Unsafe.BitCast<TSample, ushort>(sample));

        if (typeof(TSample) == typeof(Half))
        {
            uint bits = BitConverter.HalfToUInt16Bits(unsafe(Unsafe.BitCast<TSample, Half>(sample)));
            if ((bits & 0x7FFF) > 0x7C00)
            {
                bits &= 0x7FFF;
            }

            return (bits & 0x8000) != 0 ? ~bits & 0xFFFF : bits | 0x8000;
        }

        if (typeof(TSample) != typeof(float))
            throw UnsupportedType.Create<TSample>();

        var value = BitConverter.SingleToUInt32Bits(unsafe(Unsafe.BitCast<TSample, float>(sample)));
        if ((value & 0x7FFF_FFFF) > 0x7F80_0000)
        {
            value &= 0x7FFF_FFFF;
        }

        return (value & 0x8000_0000) != 0 ? ~value : value | 0x8000_0000;
    }

    /// <summary>Gets the sample of a key (the inverse of <see cref="ToKey"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TSample FromKey<TSample>(uint key)
        where TSample : unmanaged
    {
        if (typeof(TSample) == typeof(byte))
        {
            var b = (byte)key;
            return unsafe(Unsafe.BitCast<byte, TSample>(b));
        }

        if (typeof(TSample) == typeof(ushort))
        {
            var s = (ushort)key;
            return unsafe(Unsafe.BitCast<ushort, TSample>(s));
        }

        if (typeof(TSample) == typeof(Half))
        {
            var h = BitConverter.UInt16BitsToHalf((ushort)((key & 0x8000) != 0 ? key & 0x7FFF : ~key & 0xFFFF));
            return unsafe(Unsafe.BitCast<Half, TSample>(h));
        }

        if (typeof(TSample) != typeof(float))
            throw UnsupportedType.Create<TSample>();

        var f = BitConverter.UInt32BitsToSingle((key & 0x8000_0000) != 0 ? key & 0x7FFF_FFFF : ~key);
        return unsafe(Unsafe.BitCast<float, TSample>(f));
    }

    private static void Apply<TSample>(PixelStorage storage, MedianPlan plan, CancellationToken cancellationToken)
        where TSample : unmanaged
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (plan.UsesSortingNetwork)
        {
            if (typeof(TSample) == typeof(byte))
            {
                ApplyNetwork<TSample, byte>(storage, plan, cancellationToken);
            }
            else if (typeof(TSample) == typeof(float))
            {
                ApplyNetwork<TSample, uint>(storage, plan, cancellationToken);
            }
            else
            {
                ApplyNetwork<TSample, ushort>(storage, plan, cancellationToken);
            }

            return;
        }

        // Single-precision keys are replaced by their ranks when the frame has few distinct ones (before any row is loaded)
        plan.RankedLevels = typeof(TSample) == typeof(float) && plan.CanRankKeys ? RankKeys(storage, plan) : 0;

        // Every band reads its halos from the original pixels: load them all before the first row is rewritten (each
        // worker loads the halos of its band into its own keys)
        var workers = plan.Workers;
        if (workers == 1)
        {
            LoadHalos(0);
        }
        else
        {
            RowBands.RunParallelInBandOrder(workers, LoadHalos);
        }

        void LoadHalos(int band)
        {
            var keys = plan.GetKeys(band);
            var start = plan.GetBandStart(band);
            var end = plan.GetBandStart(band + 1);
            for (var i = 0; i < plan.Radius; i++)
            {
                LoadRow<TSample>(storage, start - plan.Radius + i, plan, keys.Slice((plan.Diameter + i) * plan.PaddedLength, plan.PaddedLength));
                LoadRow<TSample>(storage, end + i, plan, keys.Slice((plan.Diameter + plan.Radius + i) * plan.PaddedLength, plan.PaddedLength));
            }
        }

        // The histograms of the keys: the loops are compiled for each size of key
        if (typeof(TSample) == typeof(byte))
        {
            FilterBands<TSample, NarrowHistograms>(storage, plan, cancellationToken);
        }
        else if (typeof(TSample) == typeof(float))
        {
            switch (plan.RankedLevels)
            {
                case 2:
                    FilterBands<TSample, NarrowHistograms>(storage, plan, cancellationToken);
                    break;
                case 4:
                    FilterBands<TSample, WideHistograms>(storage, plan, cancellationToken);
                    break;
                default:
                    FilterBands<TSample, SplitHistograms>(storage, plan, cancellationToken);
                    break;
            }
        }
        else
        {
            FilterBands<TSample, WideHistograms>(storage, plan, cancellationToken);
        }
    }

    private static void FilterBands<TSample, THistograms>(PixelStorage storage, MedianPlan plan, CancellationToken cancellationToken)
        where TSample : unmanaged
        where THistograms : struct, IHistograms
    {
        if (plan.Workers == 1)
        {
            FilterBand<TSample, THistograms>(storage, plan, 0, cancellationToken);
            return;
        }

        RowBands.RunParallel(plan.Workers, band => FilterBand<TSample, THistograms>(storage, plan, band, cancellationToken));
    }

    private static void FilterBand<TSample, THistograms>(PixelStorage storage, MedianPlan plan, int band, CancellationToken cancellationToken)
        where TSample : unmanaged
        where THistograms : struct, IHistograms
    {
        var keys = plan.GetKeys(band);
        var counts = plan.GetCounts(band);
        var start = plan.GetBandStart(band);
        var end = plan.GetBandStart(band + 1);
        var radius = plan.Radius;
        var diameter = plan.Diameter;
        var width = plan.Size.Width;
        var channels = plan.Channels;
        var output = keys.Slice((diameter + (2 * radius)) * plan.PaddedLength, width * channels);
        var rank = plan.Rank;
        // On the stack up to 1 KB: a band runs on a worker thread, whose stack can be small
        Span<int> rows = diameter <= 256 ? stackalloc int[diameter] : new int[diameter];

        // The group of keys each low-bits tree counts (32-bit keys), none yet
        Span<int> active = stackalloc int[channels];
        active.Fill(-1);

        // The rows of the band in the window of its first row
        for (var y = start; y <= start + radius && y < end; y++)
        {
            LoadRow<TSample>(storage, y, plan, GetRingRow(plan, keys, y));
        }

        try
        {
            for (var y = start; y < end; y++)
            {
                if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (y == start)
                {
                    GetWindowRows(plan, start, end, y, rows);
                    for (var j = 0; j < diameter; j++)
                    {
                        Count<THistograms>(plan, counts, active, keys.Slice(rows[j], diameter * channels), 1);
                    }

                    FilterRow<THistograms>(plan, keys, counts, active, rows, output, rank, rightward: true);
                }
                else
                {
                    // Step down at the column where the previous row ended: the top row of the window leaves it, then its
                    // ring row receives the row that enters it
                    var rightward = ((y - start) & 1) == 0;
                    var column = rightward ? 0 : (width - 1) * channels;
                    GetWindowRows(plan, start, end, y - 1, rows);
                    Count<THistograms>(plan, counts, active, keys.Slice(rows[0] + column, diameter * channels), -1);
                    if (y + radius < end)
                    {
                        LoadRow<TSample>(storage, y + radius, plan, GetRingRow(plan, keys, y + radius));
                    }

                    GetWindowRows(plan, start, end, y, rows);
                    Count<THistograms>(plan, counts, active, keys.Slice(rows[diameter - 1] + column, diameter * channels), 1);
                    FilterRow<THistograms>(plan, keys, counts, active, rows, output, rank, rightward);
                }

                var samples = unsafe(MemoryMarshal.Cast<byte, TSample>(storage.GetRowSpanCore(y)));
                if (typeof(TSample) == typeof(float) && plan.RankedLevels != 0)
                {
                    var sortedKeys = plan.GetRankedKeys();
                    for (var i = 0; i < output.Length; i++)
                    {
                        samples[i] = FromKey<TSample>(sortedKeys[(int)output[i]]);
                    }
                }
                else
                {
                    for (var i = 0; i < output.Length; i++)
                    {
                        samples[i] = FromKey<TSample>(output[i]);
                    }
                }
            }
        }
        finally
        {
            // The scratch serves the next frame
            counts.Clear();
        }
    }

    /// <summary>
    /// Sets the medians of a row, the window moving one column at a time in the given direction from the column where the
    /// histograms are (the first or the last one): each step removes the column that leaves the window and adds the one
    /// that enters it.
    /// </summary>
    private static void FilterRow<THistograms>(MedianPlan plan, Span<uint> keys, Span<int> counts, Span<int> active, ReadOnlySpan<int> rows, Span<uint> output, int rank, bool rightward)
        where THistograms : struct, IHistograms
    {
        var width = plan.Size.Width;
        var channels = plan.Channels;
        var diameter = plan.Diameter;
        var histogramLength = plan.HistogramLength;
        for (var step = 0; step < width; step++)
        {
            var x = rightward ? step : width - 1 - step;
            if (step > 0)
            {
                // Rightward, column x - 1 leaves and padded column x + diameter - 1 enters; leftward, padded column
                // x + diameter leaves and x enters
                // A key that leaves and enters the same histogram changes nothing (flat areas)
                var leaving = (rightward ? x - 1 : x + diameter) * channels;
                var entering = (rightward ? x + diameter - 1 : x) * channels;
                for (var j = 0; j < rows.Length; j++)
                {
                    for (var c = 0; c < channels; c++)
                    {
                        var removed = keys[rows[j] + leaving + c];
                        var added = keys[rows[j] + entering + c];
                        if (removed != added)
                        {
                            THistograms.Update(counts, c * histogramLength, active, c, removed, -1);
                            THistograms.Update(counts, c * histogramLength, active, c, added, 1);
                        }
                    }
                }
            }

            for (var c = 0; c < channels; c++)
            {
                output[(x * channels) + c] = THistograms.Select(plan, keys, counts, active, rows, x, c, rank);
            }
        }
    }

    /// <summary>Adds (<paramref name="delta"/> 1) or removes (-1) the keys of consecutive pixels to the histograms of their samples.</summary>
    private static void Count<THistograms>(MedianPlan plan, Span<int> counts, ReadOnlySpan<int> active, ReadOnlySpan<uint> keys, int delta)
        where THistograms : struct, IHistograms
    {
        var channels = plan.Channels;
        for (var i = 0; i < keys.Length; i += channels)
        {
            for (var c = 0; c < channels; c++)
            {
                THistograms.Update(counts, c * plan.HistogramLength, active, c, keys[i + c], delta);
            }
        }
    }

    /// <summary>Adds <paramref name="delta"/> to the counter of a 16-bit key at every level of the tree at <paramref name="histogram"/>: levels of 16, 256, 4096 and 65,536 counters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UpdateWide(Span<int> counts, int histogram, uint key, int delta)
    {
        counts[histogram + (int)(key >> 12)] += delta;
        counts[histogram + 16 + (int)(key >> 8)] += delta;
        counts[histogram + 272 + (int)(key >> 4)] += delta;
        counts[histogram + 4368 + (int)key] += delta;
    }

    /// <summary>
    /// Gets the key of rank <paramref name="rank"/> (from 0) of the tree at <paramref name="histogram"/>, walking down its
    /// levels (16 counters at most per level), and the rank of the key among the keys equal to it.
    /// </summary>
    private static uint SelectInTree(Span<int> counts, int histogram, int levels, int rank, out int residual)
    {
        var remaining = rank;
        var node = 0;
        var offset = histogram;
        var size = 16;
        for (var level = 0; level < levels; level++)
        {
            var first = offset + (node * 16);
            var digit = 0;
            while (remaining >= counts[first + digit])
            {
                remaining -= counts[first + digit];
                digit++;
            }

            node = (node * 16) + digit;
            offset += size;
            size *= 16;
        }

        residual = remaining;
        return (uint)node;
    }

    /// <summary>The histograms of the keys of one size.</summary>
    private interface IHistograms
    {
        /// <summary>Adds <paramref name="delta"/> to the counters of a key of sample <paramref name="channel"/> in the histogram at <paramref name="histogram"/>.</summary>
        static abstract void Update(Span<int> counts, int histogram, ReadOnlySpan<int> active, int channel, uint key, int delta);

        /// <summary>Gets the key of rank <paramref name="rank"/> of sample <paramref name="channel"/> of the window whose first column is <paramref name="x"/>.</summary>
        static abstract uint Select(MedianPlan plan, ReadOnlySpan<uint> keys, Span<int> counts, Span<int> active, ReadOnlySpan<int> rows, int x, int channel, int rank);
    }

    /// <summary>8-bit keys: a tree of 2 levels.</summary>
    private readonly struct NarrowHistograms : IHistograms
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Update(Span<int> counts, int histogram, ReadOnlySpan<int> active, int channel, uint key, int delta)
        {
            counts[histogram + (int)(key >> 4)] += delta;
            counts[histogram + 16 + (int)key] += delta;
        }

        public static uint Select(MedianPlan plan, ReadOnlySpan<uint> keys, Span<int> counts, Span<int> active, ReadOnlySpan<int> rows, int x, int channel, int rank)
            => SelectInTree(counts, channel * plan.HistogramLength, 2, rank, out _);
    }

    /// <summary>16-bit keys: a tree of 4 levels.</summary>
    private readonly struct WideHistograms : IHistograms
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Update(Span<int> counts, int histogram, ReadOnlySpan<int> active, int channel, uint key, int delta)
            => UpdateWide(counts, histogram, key, delta);

        public static uint Select(MedianPlan plan, ReadOnlySpan<uint> keys, Span<int> counts, Span<int> active, ReadOnlySpan<int> rows, int x, int channel, int rank)
            => SelectInTree(counts, channel * plan.HistogramLength, 4, rank, out _);
    }

    /// <summary>
    /// 32-bit keys: a tree of their high 16 bits (the group of the key), followed by a tree of the low 16 bits of the keys
    /// of the active group of the sample only.
    /// </summary>
    private readonly struct SplitHistograms : IHistograms
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Update(Span<int> counts, int histogram, ReadOnlySpan<int> active, int channel, uint key, int delta)
        {
            var high = key >> 16;
            UpdateWide(counts, histogram, high, delta);
            if ((int)high == active[channel])
            {
                UpdateWide(counts, histogram + MedianPlan.WideTreeLength, key & 0xFFFF, delta);
            }
        }

        /// <summary>
        /// Gets the group of the key from the first tree, then its low 16 bits from the second one, rebuilt from the window
        /// when it counts another group.
        /// </summary>
        public static uint Select(MedianPlan plan, ReadOnlySpan<uint> keys, Span<int> counts, Span<int> active, ReadOnlySpan<int> rows, int x, int channel, int rank)
        {
            var histogram = channel * plan.HistogramLength;
            var group = SelectInTree(counts, histogram, 4, rank, out var residual);
            var low = histogram + MedianPlan.WideTreeLength;
            if ((int)group != active[channel])
            {
                // Remove the keys of the previous group and add those of the new one, in a single pass over the window
                var previous = (uint)active[channel];
                var channels = plan.Channels;
                var diameter = plan.Diameter;
                for (var j = 0; j < rows.Length; j++)
                {
                    var window = keys.Slice(rows[j] + (x * channels) + channel, ((diameter - 1) * channels) + 1);
                    for (var i = 0; i < window.Length; i += channels)
                    {
                        var key = window[i];
                        var high = key >> 16;
                        if (high == group)
                        {
                            UpdateWide(counts, low, key & 0xFFFF, 1);
                        }
                        else if (high == previous)
                        {
                            UpdateWide(counts, low, key & 0xFFFF, -1);
                        }
                    }
                }

                active[channel] = (int)group;
            }

            return (group << 16) | SelectInTree(counts, low, 4, residual, out _);
        }
    }

    /// <summary>Sets the positions in the key scratch of the padded rows of the window of row <paramref name="y"/>, from the top one.</summary>
    private static void GetWindowRows(MedianPlan plan, int start, int end, int y, Span<int> rows)
    {
        var radius = plan.Radius;
        for (var j = 0; j < rows.Length; j++)
        {
            var source = y - radius + j;
            var row = source < start ? plan.Diameter + (source - (start - radius))
                : source >= end ? plan.Diameter + radius + (source - end)
                : source % plan.Diameter;
            rows[j] = row * plan.PaddedLength;
        }
    }

    private static Span<uint> GetRingRow(MedianPlan plan, Span<uint> keys, int y)
        => keys.Slice(y % plan.Diameter * plan.PaddedLength, plan.PaddedLength);

    /// <summary>Loads the keys of row <paramref name="y"/> (mapped by the edge mode, the keys of zero samples when it reads nothing), padded by the radius on each side.</summary>
    private static void LoadRow<TSample>(PixelStorage storage, int y, MedianPlan plan, Span<uint> destination)
        where TSample : unmanaged
    {
        var zero = ToKey<TSample>(default);
        var source = plan.MapRow(y);
        if (source < 0)
        {
            if (typeof(TSample) == typeof(float) && plan.RankedLevels != 0)
            {
                var slots = plan.GetRankSlots();
                var sortedKeys = plan.GetRankedKeys();
                zero = GetRank(slots, sortedKeys, zero);
            }

            destination.Fill(zero);
            return;
        }

        var channels = plan.Channels;
        var width = plan.Size.Width;
        var radius = plan.Radius;
        var samples = unsafe(MemoryMarshal.Cast<byte, TSample>(storage.GetRowSpanCore(source)))[..(width * channels)];
        var row = destination.Slice(radius * channels, samples.Length);
        if (typeof(TSample) == typeof(float) && plan.RankedLevels != 0)
        {
            var slots = plan.GetRankSlots();
            var sortedKeys = plan.GetRankedKeys();
            zero = GetRank(slots, sortedKeys, zero);
            for (var i = 0; i < samples.Length; i++)
            {
                row[i] = GetRank(slots, sortedKeys, ToKey(samples[i]));
            }
        }
        else
        {
            for (var i = 0; i < samples.Length; i++)
            {
                row[i] = ToKey(samples[i]);
            }
        }

        for (var i = 0; i < radius; i++)
        {
            FillPadding(destination, i, plan.MapColumn(i - radius), radius, channels, zero);
            FillPadding(destination, radius + width + i, plan.MapColumn(width + i), radius, channels, zero);
        }
    }

    /// <summary>
    /// Ranks the single-precision keys of a frame (<see cref="MedianPlan.RankedLevels"/>): collects its distinct keys and
    /// the key of zero samples in the hash table of the plan, at most <see cref="MedianPlan.MaxRankedKeys"/>, sorts them,
    /// then stores the rank of every key in the table. Returns the number of levels of the trees that count the ranks, or
    /// 0 when the frame has more distinct keys, or keys that share too many slots: a key is found in at most
    /// <see cref="MaxRankProbes"/> slots, whatever the samples.
    /// </summary>
    private static int RankKeys(PixelStorage storage, MedianPlan plan)
    {
        var slots = plan.GetRankSlots();
        var sortedKeys = plan.GetRankedKeys();
        slots.Clear();
        var count = 0;
        var previous = ToKey(0f);
        _ = TryAdd(slots, sortedKeys, ref count, previous);
        var length = plan.Size.Width * plan.Channels;
        for (var y = 0; y < plan.Size.Height; y++)
        {
            var samples = unsafe(MemoryMarshal.Cast<byte, float>(storage.GetRowSpanCore(y)))[..length];
            foreach (var sample in samples)
            {
                // Neighboring samples are often equal (flat areas, constant alpha)
                var key = ToKey(sample);
                if (key != previous)
                {
                    if (!TryAdd(slots, sortedKeys, ref count, key))
                        return 0;

                    previous = key;
                }
            }
        }

        // The table held the index of every key in the order they were found: it now holds their ranks
        var keys = sortedKeys[..count];
        keys.Sort();
        slots.Clear();
        for (var rank = 0; rank < keys.Length; rank++)
        {
            var slot = GetSlot(keys[rank]);
            var probes = 0;
            while (slots[slot] != 0)
            {
                if (++probes == MaxRankProbes)
                    return 0;

                slot = (slot + 1) & (MedianPlan.RankSlotCount - 1);
            }

            slots[slot] = rank + 1;
        }

        return count <= 256 ? 2 : 4;

        static bool TryAdd(Span<int> slots, Span<uint> keys, ref int count, uint key)
        {
            var slot = GetSlot(key);
            for (var probes = 0; probes < MaxRankProbes; probes++)
            {
                var index = slots[slot];
                if (index == 0)
                {
                    if (count == MedianPlan.MaxRankedKeys)
                        return false;

                    keys[count] = key;
                    count++;
                    slots[slot] = count;
                    return true;
                }

                if (keys[index - 1] == key)
                    return true;

                slot = (slot + 1) & (MedianPlan.RankSlotCount - 1);
            }

            return false;
        }
    }

    /// <summary>Gets the rank of a key of the frame in the tables of <see cref="RankKeys"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetRank(ReadOnlySpan<int> slots, ReadOnlySpan<uint> sortedKeys, uint key)
    {
        var slot = GetSlot(key);
        while (true)
        {
            var rank = slots[slot] - 1;
            if (sortedKeys[rank] == key)
                return (uint)rank;

            slot = (slot + 1) & (MedianPlan.RankSlotCount - 1);
        }
    }

    /// <summary>
    /// The most slots of the hash table of the ranked keys a key is looked for in: the table is at most half full, and
    /// keys chosen to share a slot would make every lookup walk all of them.
    /// </summary>
    private const int MaxRankProbes = 128;

    /// <summary>Gets the first slot of a key in the hash table of the ranked keys (Fibonacci hashing).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetSlot(uint key) => (int)((key * 0x9E37_79B1u) >> (32 - 17));

    private static void FillPadding(Span<uint> padded, int pixel, int sourceColumn, int radius, int channels, uint zero)
    {
        var destination = padded.Slice(pixel * channels, channels);
        if (sourceColumn < 0)
        {
            destination.Fill(zero);
        }
        else
        {
            padded.Slice((radius + sourceColumn) * channels, channels).CopyTo(destination);
        }
    }

    /// <summary>
    /// Filters with a network (<see cref="MedianPlan.UsesSortingNetwork"/>): the keys of the rows have the size of the
    /// samples (<typeparamref name="TKey"/>: <see cref="byte"/>, <see cref="ushort"/> for 16-bit and half-precision samples,
    /// <see cref="uint"/> for single-precision ones), and the selected keys are written to the row, then turned back into
    /// samples.
    /// </summary>
    private static void ApplyNetwork<TSample, TKey>(PixelStorage storage, MedianPlan plan, CancellationToken cancellationToken)
        where TSample : unmanaged
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        // Every band reads its halos from the original pixels: load them all before the first row is rewritten (each
        // worker loads the halos of its band into its own keys)
        var workers = plan.Workers;
        var paddedLength = plan.PaddedLength;
        var radius = plan.Radius;
        if (workers == 1)
        {
            LoadHalos(0);
        }
        else
        {
            RowBands.RunParallelInBandOrder(workers, LoadHalos);
        }

        void LoadHalos(int band)
        {
            var keys = GetNetworkKeys<TKey>(plan, band);
            var start = plan.GetBandStart(band);
            var end = plan.GetBandStart(band + 1);
            for (var i = 0; i < radius; i++)
            {
                LoadKeys<TSample, TKey>(storage, start - radius + i, plan, keys.Slice((plan.Diameter + i) * paddedLength, paddedLength));
                LoadKeys<TSample, TKey>(storage, end + i, plan, keys.Slice((plan.Diameter + radius + i) * paddedLength, paddedLength));
            }
        }

        if (workers == 1)
        {
            FilterBandNetwork<TSample, TKey>(storage, plan, 0, cancellationToken);
            return;
        }

        RowBands.RunParallel(workers, band => FilterBandNetwork<TSample, TKey>(storage, plan, band, cancellationToken));
    }

    private static void FilterBandNetwork<TSample, TKey>(PixelStorage storage, MedianPlan plan, int band, CancellationToken cancellationToken)
        where TSample : unmanaged
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        var keys = GetNetworkKeys<TKey>(plan, band);
        var start = plan.GetBandStart(band);
        var end = plan.GetBandStart(band + 1);
        var paddedLength = plan.PaddedLength;
        var length = plan.Size.Width * plan.Channels;
        var radius = plan.Radius;
        var diameter = plan.Diameter;
        Span<int> rows = stackalloc int[diameter];

        // The sorted columns of 5x5 windows, after the ring and the halos
        var sorted = plan.UsesMedian25 ? keys.Slice((diameter + (2 * radius)) * paddedLength, 5 * paddedLength) : [];

        // The rows of the band in the window of its first row
        for (var y = start; y <= start + radius && y < end; y++)
        {
            LoadKeys<TSample, TKey>(storage, y, plan, keys.Slice(y % diameter * paddedLength, paddedLength));
        }

        for (var y = start; y < end; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (y > start && y + radius < end)
            {
                LoadKeys<TSample, TKey>(storage, y + radius, plan, keys.Slice((y + radius) % diameter * paddedLength, paddedLength));
            }

            // The keys of the row are in the ring: the row receives the selected keys, then the samples of these keys
            GetWindowRows(plan, start, end, y, rows);
            var output = unsafe(MemoryMarshal.Cast<byte, TKey>(storage.GetRowSpanCore(y)))[..length];
            if (radius == 1)
            {
                SelectRow<TKey>(keys.Slice(rows[0], paddedLength), keys.Slice(rows[1], paddedLength), keys.Slice(rows[2], paddedLength), output, plan.Channels, plan.Rank);
            }
            else if (plan.UsesMedian25)
            {
                SelectMedian25<TKey>(keys, rows, paddedLength, sorted, output, plan.Channels);
            }
            else
            {
                SelectBits<TKey>(keys, rows, diameter, plan.Channels, plan.Rank, output);
            }

            ConvertKeys<TSample, TKey>(output, toKeys: false);
        }
    }

    private static Span<TKey> GetNetworkKeys<TKey>(MedianPlan plan, int worker)
        where TKey : unmanaged
        => unsafe(MemoryMarshal.Cast<uint, TKey>(plan.GetKeys(worker)));

    /// <summary>Loads the keys of row <paramref name="y"/> as <see cref="LoadRow"/> does, in keys of the size of the samples.</summary>
    private static void LoadKeys<TSample, TKey>(PixelStorage storage, int y, MedianPlan plan, Span<TKey> destination)
        where TSample : unmanaged
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        var zero = TKey.CreateTruncating(ToKey<TSample>(default));
        var source = plan.MapRow(y);
        if (source < 0)
        {
            destination.Fill(zero);
            return;
        }

        var channels = plan.Channels;
        var width = plan.Size.Width;
        var radius = plan.Radius;
        var row = destination.Slice(radius * channels, width * channels);
        var samples = unsafe(MemoryMarshal.Cast<byte, TKey>(storage.GetRowSpanCore(source)));
        samples[..row.Length].CopyTo(row);
        ConvertKeys<TSample, TKey>(row, toKeys: true);
        for (var i = 0; i < radius; i++)
        {
            FillPadding(destination, i, plan.MapColumn(i - radius), radius, channels, zero);
            FillPadding(destination, radius + width + i, plan.MapColumn(width + i), radius, channels, zero);
        }
    }

    private static void FillPadding<TKey>(Span<TKey> padded, int pixel, int sourceColumn, int radius, int channels, TKey zero)
        where TKey : unmanaged
    {
        var destination = padded.Slice(pixel * channels, channels);
        if (sourceColumn < 0)
        {
            destination.Fill(zero);
        }
        else
        {
            padded.Slice((radius + sourceColumn) * channels, channels).CopyTo(destination);
        }
    }

    /// <summary>
    /// Replaces the bits of half-precision or single-precision samples by their keys (<see cref="ToKey"/>), or keys by the
    /// bits of their samples (<see cref="FromKey"/>), in place; the keys of 8-bit and 16-bit samples are their bits.
    /// </summary>
    internal static void ConvertKeys<TSample, TKey>(Span<TKey> values, bool toKeys)
        where TSample : unmanaged
        where TKey : unmanaged
    {
        if (typeof(TSample) == typeof(float))
        {
            var bits = unsafe(MemoryMarshal.Cast<TKey, uint>(values));
            var i = 0;
            if (Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar)
            {
                ref var start = ref unsafe(MemoryMarshal.GetReference(bits));
                if (Vector256.IsHardwareAccelerated)
                {
                    for (; i + Vector256<uint>.Count <= bits.Length; i += Vector256<uint>.Count)
                    {
                        var value = unsafe(Vector256.LoadUnsafe(ref start, (nuint)i));
                        unsafe { (toKeys ? SingleToKeys(value) : KeysToSingle(value)).StoreUnsafe(ref start, (nuint)i); }
                    }
                }

                for (; i + Vector128<uint>.Count <= bits.Length; i += Vector128<uint>.Count)
                {
                    var value = unsafe(Vector128.LoadUnsafe(ref start, (nuint)i));
                    unsafe { (toKeys ? SingleToKeys(value) : KeysToSingle(value)).StoreUnsafe(ref start, (nuint)i); }
                }
            }

            for (; i < bits.Length; i++)
            {
                bits[i] = toKeys ? ToKey(BitConverter.UInt32BitsToSingle(bits[i])) : BitConverter.SingleToUInt32Bits(FromKey<float>(bits[i]));
            }
        }
        else if (typeof(TSample) == typeof(Half))
        {
            var bits = unsafe(MemoryMarshal.Cast<TKey, ushort>(values));
            var i = 0;
            if (Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar)
            {
                ref var start = ref unsafe(MemoryMarshal.GetReference(bits));
                if (Vector256.IsHardwareAccelerated)
                {
                    for (; i + Vector256<ushort>.Count <= bits.Length; i += Vector256<ushort>.Count)
                    {
                        var value = unsafe(Vector256.LoadUnsafe(ref start, (nuint)i));
                        unsafe { (toKeys ? HalfToKeys(value) : KeysToHalf(value)).StoreUnsafe(ref start, (nuint)i); }
                    }
                }

                for (; i + Vector128<ushort>.Count <= bits.Length; i += Vector128<ushort>.Count)
                {
                    var value = unsafe(Vector128.LoadUnsafe(ref start, (nuint)i));
                    unsafe { (toKeys ? HalfToKeys(value) : KeysToHalf(value)).StoreUnsafe(ref start, (nuint)i); }
                }
            }

            for (; i < bits.Length; i++)
            {
                bits[i] = toKeys ? (ushort)ToKey(BitConverter.UInt16BitsToHalf(bits[i])) : BitConverter.HalfToUInt16Bits(FromKey<Half>(bits[i]));
            }
        }
    }

    // The keys of ToKey: a number that is not a number is made positive, then the sign bit is set for positive numbers and
    // every bit is inverted for negative ones; FromKey inverts every bit of the keys whose high bit is clear
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> SingleToKeys(Vector128<uint> value)
    {
        var magnitude = value & Vector128.Create(0x7FFF_FFFFu);
        value = Vector128.ConditionalSelect(Vector128.GreaterThan(magnitude.AsInt32(), Vector128.Create(0x7F80_0000)).AsUInt32(), magnitude, value);
        return value ^ (Vector128.ShiftRightArithmetic(value.AsInt32(), 31).AsUInt32() | Vector128.Create(0x8000_0000u));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> SingleToKeys(Vector256<uint> value)
    {
        var magnitude = value & Vector256.Create(0x7FFF_FFFFu);
        value = Vector256.ConditionalSelect(Vector256.GreaterThan(magnitude.AsInt32(), Vector256.Create(0x7F80_0000)).AsUInt32(), magnitude, value);
        return value ^ (Vector256.ShiftRightArithmetic(value.AsInt32(), 31).AsUInt32() | Vector256.Create(0x8000_0000u));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> KeysToSingle(Vector128<uint> key) => key ^ (~Vector128.ShiftRightArithmetic(key.AsInt32(), 31).AsUInt32() | Vector128.Create(0x8000_0000u));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> KeysToSingle(Vector256<uint> key) => key ^ (~Vector256.ShiftRightArithmetic(key.AsInt32(), 31).AsUInt32() | Vector256.Create(0x8000_0000u));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> HalfToKeys(Vector128<ushort> value)
    {
        var magnitude = value & Vector128.Create((ushort)0x7FFF);
        value = Vector128.ConditionalSelect(Vector128.GreaterThan(magnitude.AsInt16(), Vector128.Create((short)0x7C00)).AsUInt16(), magnitude, value);
        return value ^ (Vector128.ShiftRightArithmetic(value.AsInt16(), 15).AsUInt16() | Vector128.Create((ushort)0x8000));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ushort> HalfToKeys(Vector256<ushort> value)
    {
        var magnitude = value & Vector256.Create((ushort)0x7FFF);
        value = Vector256.ConditionalSelect(Vector256.GreaterThan(magnitude.AsInt16(), Vector256.Create((short)0x7C00)).AsUInt16(), magnitude, value);
        return value ^ (Vector256.ShiftRightArithmetic(value.AsInt16(), 15).AsUInt16() | Vector256.Create((ushort)0x8000));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> KeysToHalf(Vector128<ushort> key) => key ^ (~Vector128.ShiftRightArithmetic(key.AsInt16(), 15).AsUInt16() | Vector128.Create((ushort)0x8000));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ushort> KeysToHalf(Vector256<ushort> key) => key ^ (~Vector256.ShiftRightArithmetic(key.AsInt16(), 15).AsUInt16() | Vector256.Create((ushort)0x8000));

    /// <summary>
    /// Sets every key of <paramref name="output"/> to the key of rank <paramref name="rank"/> of its window of 3x3 pixels: key
    /// <c>i</c> of the output is selected among the keys <c>i</c>, <c>i + channels</c> and <c>i + 2 channels</c> of the 3
    /// padded rows. The median sorts the 3 keys of each column and takes the median of the largest of the smallest keys, the
    /// median of the middle keys and the smallest of the largest keys; other ranks sort the 9 keys (25 exchanges).
    /// </summary>
    internal static void SelectRow<TKey>(ReadOnlySpan<TKey> top, ReadOnlySpan<TKey> middle, ReadOnlySpan<TKey> bottom, Span<TKey> output, int channels, int rank)
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        var done = 0;
        if (Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar)
        {
            done = Vector512.IsHardwareAccelerated && output.Length >= Vector512<TKey>.Count ? SelectRowVectors<TKey, Vector512<TKey>, Lanes512<TKey>>(top, middle, bottom, output, channels, rank)
                : Vector256.IsHardwareAccelerated && output.Length >= Vector256<TKey>.Count ? SelectRowVectors<TKey, Vector256<TKey>, Lanes256<TKey>>(top, middle, bottom, output, channels, rank)
                : SelectRowVectors<TKey, Vector128<TKey>, Lanes128<TKey>>(top, middle, bottom, output, channels, rank);
        }

        for (var i = done; i < output.Length; i++)
        {
            var c1 = i + channels;
            var c2 = c1 + channels;
            output[i] = rank == 4
                ? Median9<TKey, TKey, ScalarLanes<TKey>>(top[i], top[c1], top[c2], middle[i], middle[c1], middle[c2], bottom[i], bottom[c1], bottom[c2])
                : Select9<TKey, TKey, ScalarLanes<TKey>>(top[i], top[c1], top[c2], middle[i], middle[c1], middle[c2], bottom[i], bottom[c1], bottom[c2], rank);
        }
    }

    /// <summary>The reference of <see cref="SelectRow"/>: the 9 keys of every window are sorted.</summary>
    internal static void SelectRowScalar<TKey>(ReadOnlySpan<TKey> top, ReadOnlySpan<TKey> middle, ReadOnlySpan<TKey> bottom, Span<TKey> output, int channels, int rank)
        where TKey : unmanaged, IBinaryInteger<TKey>
    {
        Span<TKey> window = stackalloc TKey[9];
        for (var i = 0; i < output.Length; i++)
        {
            for (var k = 0; k < 3; k++)
            {
                window[k] = top[i + (k * channels)];
                window[3 + k] = middle[i + (k * channels)];
                window[6 + k] = bottom[i + (k * channels)];
            }

            window.Sort();
            output[i] = window[rank];
        }
    }

    /// <summary>
    /// Sets every 8-bit or 16-bit key of <paramref name="output"/> to the key of rank <paramref name="rank"/> of its window of
    /// <paramref name="diameter"/> rows (at <paramref name="rows"/> in <paramref name="keys"/>) of <paramref name="diameter"/>
    /// pixels, a bit at a time from the highest one, many windows at a time in vectors: the key of rank <c>r</c> is the
    /// largest key <c>k</c> such that at most <c>r</c> keys of the window are below <c>k</c>, so a bit is set when at most
    /// <c>r</c> keys are below the bits selected so far with that bit set.
    /// </summary>
    internal static void SelectBits<TKey>(ReadOnlySpan<TKey> keys, ReadOnlySpan<int> rows, int diameter, int channels, int rank, Span<TKey> output)
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        Debug.Assert(diameter <= 31 && (typeof(TKey) == typeof(byte) || typeof(TKey) == typeof(ushort)));
        var done = 0;
        if (Vector128.IsHardwareAccelerated && output.Length >= Vector128<TKey>.Count)
        {
            done = Vector512.IsHardwareAccelerated && output.Length >= Vector512<TKey>.Count ? SelectBitsVectors<TKey, KeyLanes512<TKey>>(keys, rows, diameter, channels, rank, output)
                : Vector256.IsHardwareAccelerated && output.Length >= Vector256<TKey>.Count ? SelectBitsVectors<TKey, KeyLanes256<TKey>>(keys, rows, diameter, channels, rank, output)
                : SelectBitsVectors<TKey, KeyLanes128<TKey>>(keys, rows, diameter, channels, rank, output);
        }

        for (var i = done; i < output.Length; i++)
        {
            var prefix = 0u;
            for (var bit = 1u << ((Unsafe.SizeOf<TKey>() * 8) - 1); bit != 0; bit >>= 1)
            {
                var candidate = prefix | bit;
                var below = 0;
                for (var j = 0; j < diameter; j++)
                {
                    var row = rows[j] + i;
                    for (var k = 0; k < diameter; k++)
                    {
                        below += uint.CreateTruncating(keys[row + (k * channels)]) < candidate ? 1 : 0;
                    }
                }

                if (below <= rank)
                {
                    prefix = candidate;
                }
            }

            output[i] = TKey.CreateTruncating(prefix);
        }
    }

    /// <summary>The vectors of <see cref="SelectBits"/>: the last vector overlaps the previous one; returns the keys selected, all of them.</summary>
    private static int SelectBitsVectors<TKey, TLanes>(ReadOnlySpan<TKey> keys, ReadOnlySpan<int> rows, int diameter, int channels, int rank, Span<TKey> output)
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
        where TLanes : struct, IKeyLanes<TKey, TLanes>
    {
        ref var source = ref unsafe(MemoryMarshal.GetReference(keys));
        ref var destination = ref unsafe(MemoryMarshal.GetReference(output));

        // The counts of 8-bit keys are 8-bit sums, widened when they can exceed 255 (each of the 4 sums is at most 255)
        var wide = typeof(TKey) == typeof(byte) && diameter * diameter > byte.MaxValue;
        var length = output.Length;
        for (var i = 0; ; i += TLanes.Count)
        {
            if (i > length - TLanes.Count)
            {
                if (i == length)
                    break;

                i = length - TLanes.Count;
            }

            var prefix = TLanes.Create(TKey.Zero);
            for (var bit = TKey.One << ((Unsafe.SizeOf<TKey>() * 8) - 1); bit != TKey.Zero; bit >>>= 1)
            {
                var candidate = prefix | TLanes.Create(bit);
                // A key below the candidate is all ones: subtracting it counts it. The keys are counted in 4 independent
                // sums (the diameter is odd: rows and columns go by pairs, then the last one)
                var below0 = TLanes.Create(TKey.Zero);
                var below1 = TLanes.Create(TKey.Zero);
                var below2 = TLanes.Create(TKey.Zero);
                var below3 = TLanes.Create(TKey.Zero);
                var last = diameter - 1;
                var columns = (nuint)(last * channels);
                for (var j = 0; j < last; j += 2)
                {
                    var top = (nuint)(rows[j] + i);
                    var bottom = (nuint)(rows[j + 1] + i);
                    nuint offset = 0;
                    for (; offset < columns; offset += (nuint)(2 * channels))
                    {
                        below0 -= TLanes.LessThan(TLanes.Load(ref source, top + offset), candidate);
                        below1 -= TLanes.LessThan(TLanes.Load(ref source, top + offset + (nuint)channels), candidate);
                        below2 -= TLanes.LessThan(TLanes.Load(ref source, bottom + offset), candidate);
                        below3 -= TLanes.LessThan(TLanes.Load(ref source, bottom + offset + (nuint)channels), candidate);
                    }

                    below0 -= TLanes.LessThan(TLanes.Load(ref source, top + offset), candidate);
                    below2 -= TLanes.LessThan(TLanes.Load(ref source, bottom + offset), candidate);
                }

                var lastRow = (nuint)(rows[last] + i);
                nuint column = 0;
                for (; column < columns; column += (nuint)(2 * channels))
                {
                    below1 -= TLanes.LessThan(TLanes.Load(ref source, lastRow + column), candidate);
                    below3 -= TLanes.LessThan(TLanes.Load(ref source, lastRow + column + (nuint)channels), candidate);
                }

                below1 -= TLanes.LessThan(TLanes.Load(ref source, lastRow + column), candidate);
                prefix = TLanes.Select(TLanes.AtMost(below0, below1, below2, below3, rank, wide), candidate, prefix);
            }

            TLanes.Store(prefix, ref destination, (nuint)i);
        }

        return length;
    }

    private interface IKeyLanes<TKey, TSelf>
        where TKey : unmanaged
        where TSelf : struct, IKeyLanes<TKey, TSelf>
    {
        static abstract int Count { get; }

        static abstract TSelf Create(TKey value);

        static abstract TSelf Load(ref TKey source, nuint index);

        static abstract void Store(TSelf value, ref TKey destination, nuint index);

        static abstract TSelf LessThan(TSelf left, TSelf right);

        /// <summary>
        /// Gets the mask of the lanes whose sum of 4 counts is at most <paramref name="rank"/>: for 8-bit lanes, in 16-bit
        /// lanes when the sum can exceed 255 (<paramref name="wide"/>; each count is at most 255).
        /// </summary>
        static abstract TSelf AtMost(TSelf count0, TSelf count1, TSelf count2, TSelf count3, int rank, bool wide);

        static abstract TSelf Select(TSelf mask, TSelf left, TSelf right);

        static abstract TSelf operator |(TSelf left, TSelf right);

        static abstract TSelf operator -(TSelf left, TSelf right);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct KeyLanes128<TKey>(Vector128<TKey> value) : IKeyLanes<TKey, KeyLanes128<TKey>>
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        private readonly Vector128<TKey> _value = value;

        public static int Count => Vector128<TKey>.Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes128<TKey> Create(TKey value) => new(Vector128.Create(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes128<TKey> Load(ref TKey source, nuint index) => new(unsafe(Vector128.LoadUnsafe(ref source, index)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(KeyLanes128<TKey> value, ref TKey destination, nuint index)
        {
            unsafe { value._value.StoreUnsafe(ref destination, index); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes128<TKey> LessThan(KeyLanes128<TKey> left, KeyLanes128<TKey> right) => new(Vector128.LessThan(left._value, right._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes128<TKey> AtMost(KeyLanes128<TKey> count0, KeyLanes128<TKey> count1, KeyLanes128<TKey> count2, KeyLanes128<TKey> count3, int rank, bool wide)
        {
            if (typeof(TKey) != typeof(byte) || !wide)
                return new(Vector128.LessThanOrEqual((count0._value + count1._value) + (count2._value + count3._value), Vector128.Create(TKey.CreateTruncating(rank))));

            var lower = (Vector128.WidenLower(count0._value.AsByte()) + Vector128.WidenLower(count1._value.AsByte())) + (Vector128.WidenLower(count2._value.AsByte()) + Vector128.WidenLower(count3._value.AsByte()));
            var upper = (Vector128.WidenUpper(count0._value.AsByte()) + Vector128.WidenUpper(count1._value.AsByte())) + (Vector128.WidenUpper(count2._value.AsByte()) + Vector128.WidenUpper(count3._value.AsByte()));
            var ranks = Vector128.Create((ushort)rank);
            return new(Vector128.Narrow(Vector128.LessThanOrEqual(lower, ranks), Vector128.LessThanOrEqual(upper, ranks)).As<byte, TKey>());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes128<TKey> Select(KeyLanes128<TKey> mask, KeyLanes128<TKey> left, KeyLanes128<TKey> right) => new(Vector128.ConditionalSelect(mask._value, left._value, right._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes128<TKey> operator |(KeyLanes128<TKey> left, KeyLanes128<TKey> right) => new(left._value | right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes128<TKey> operator -(KeyLanes128<TKey> left, KeyLanes128<TKey> right) => new(left._value - right._value);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct KeyLanes256<TKey>(Vector256<TKey> value) : IKeyLanes<TKey, KeyLanes256<TKey>>
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        private readonly Vector256<TKey> _value = value;

        public static int Count => Vector256<TKey>.Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes256<TKey> Create(TKey value) => new(Vector256.Create(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes256<TKey> Load(ref TKey source, nuint index) => new(unsafe(Vector256.LoadUnsafe(ref source, index)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(KeyLanes256<TKey> value, ref TKey destination, nuint index)
        {
            unsafe { value._value.StoreUnsafe(ref destination, index); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes256<TKey> LessThan(KeyLanes256<TKey> left, KeyLanes256<TKey> right) => new(Vector256.LessThan(left._value, right._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes256<TKey> AtMost(KeyLanes256<TKey> count0, KeyLanes256<TKey> count1, KeyLanes256<TKey> count2, KeyLanes256<TKey> count3, int rank, bool wide)
        {
            if (typeof(TKey) != typeof(byte) || !wide)
                return new(Vector256.LessThanOrEqual((count0._value + count1._value) + (count2._value + count3._value), Vector256.Create(TKey.CreateTruncating(rank))));

            var lower = (Vector256.WidenLower(count0._value.AsByte()) + Vector256.WidenLower(count1._value.AsByte())) + (Vector256.WidenLower(count2._value.AsByte()) + Vector256.WidenLower(count3._value.AsByte()));
            var upper = (Vector256.WidenUpper(count0._value.AsByte()) + Vector256.WidenUpper(count1._value.AsByte())) + (Vector256.WidenUpper(count2._value.AsByte()) + Vector256.WidenUpper(count3._value.AsByte()));
            var ranks = Vector256.Create((ushort)rank);
            return new(Vector256.Narrow(Vector256.LessThanOrEqual(lower, ranks), Vector256.LessThanOrEqual(upper, ranks)).As<byte, TKey>());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes256<TKey> Select(KeyLanes256<TKey> mask, KeyLanes256<TKey> left, KeyLanes256<TKey> right) => new(Vector256.ConditionalSelect(mask._value, left._value, right._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes256<TKey> operator |(KeyLanes256<TKey> left, KeyLanes256<TKey> right) => new(left._value | right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes256<TKey> operator -(KeyLanes256<TKey> left, KeyLanes256<TKey> right) => new(left._value - right._value);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct KeyLanes512<TKey>(Vector512<TKey> value) : IKeyLanes<TKey, KeyLanes512<TKey>>
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        private readonly Vector512<TKey> _value = value;

        public static int Count => Vector512<TKey>.Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes512<TKey> Create(TKey value) => new(Vector512.Create(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes512<TKey> Load(ref TKey source, nuint index) => new(unsafe(Vector512.LoadUnsafe(ref source, index)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(KeyLanes512<TKey> value, ref TKey destination, nuint index)
        {
            unsafe { value._value.StoreUnsafe(ref destination, index); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes512<TKey> LessThan(KeyLanes512<TKey> left, KeyLanes512<TKey> right) => new(Vector512.LessThan(left._value, right._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes512<TKey> AtMost(KeyLanes512<TKey> count0, KeyLanes512<TKey> count1, KeyLanes512<TKey> count2, KeyLanes512<TKey> count3, int rank, bool wide)
        {
            if (typeof(TKey) != typeof(byte) || !wide)
                return new(Vector512.LessThanOrEqual((count0._value + count1._value) + (count2._value + count3._value), Vector512.Create(TKey.CreateTruncating(rank))));

            var lower = (Vector512.WidenLower(count0._value.AsByte()) + Vector512.WidenLower(count1._value.AsByte())) + (Vector512.WidenLower(count2._value.AsByte()) + Vector512.WidenLower(count3._value.AsByte()));
            var upper = (Vector512.WidenUpper(count0._value.AsByte()) + Vector512.WidenUpper(count1._value.AsByte())) + (Vector512.WidenUpper(count2._value.AsByte()) + Vector512.WidenUpper(count3._value.AsByte()));
            var ranks = Vector512.Create((ushort)rank);
            return new(Vector512.Narrow(Vector512.LessThanOrEqual(lower, ranks), Vector512.LessThanOrEqual(upper, ranks)).As<byte, TKey>());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes512<TKey> Select(KeyLanes512<TKey> mask, KeyLanes512<TKey> left, KeyLanes512<TKey> right) => new(Vector512.ConditionalSelect(mask._value, left._value, right._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes512<TKey> operator |(KeyLanes512<TKey> left, KeyLanes512<TKey> right) => new(left._value | right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static KeyLanes512<TKey> operator -(KeyLanes512<TKey> left, KeyLanes512<TKey> right) => new(left._value - right._value);
    }

    /// <summary>
    /// Sets every key of <paramref name="output"/> to the median of its window of 5x5 pixels, whose rows are at
    /// <paramref name="rows"/> in <paramref name="keys"/>. The keys of each column of 5 are sorted first, once for the 5
    /// windows that read it (<paramref name="sorted"/>: 5 rows, the smallest keys first), then a network of 110 minimums and
    /// maximums selects the median of the 25 sorted keys of a window (<see cref="Median25"/>).
    /// </summary>
    internal static void SelectMedian25<TKey>(ReadOnlySpan<TKey> keys, ReadOnlySpan<int> rows, int paddedLength, Span<TKey> sorted, Span<TKey> output, int channels)
        where TKey : unmanaged, IBinaryInteger<TKey>, IUnsignedNumber<TKey>
    {
        ref var r0 = ref unsafe(MemoryMarshal.GetReference(keys.Slice(rows[0], paddedLength)));
        ref var r1 = ref unsafe(MemoryMarshal.GetReference(keys.Slice(rows[1], paddedLength)));
        ref var r2 = ref unsafe(MemoryMarshal.GetReference(keys.Slice(rows[2], paddedLength)));
        ref var r3 = ref unsafe(MemoryMarshal.GetReference(keys.Slice(rows[3], paddedLength)));
        ref var r4 = ref unsafe(MemoryMarshal.GetReference(keys.Slice(rows[4], paddedLength)));
        ref var s0 = ref unsafe(MemoryMarshal.GetReference(sorted[..(5 * paddedLength)]));
        ref var s1 = ref unsafe(Unsafe.Add(ref s0, paddedLength));
        ref var s2 = ref unsafe(Unsafe.Add(ref s1, paddedLength));
        ref var s3 = ref unsafe(Unsafe.Add(ref s2, paddedLength));
        ref var s4 = ref unsafe(Unsafe.Add(ref s3, paddedLength));
        ref var o = ref unsafe(MemoryMarshal.GetReference(output));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(output.Length + (4 * channels), paddedLength, nameof(output));

        var c1 = (nuint)channels;
        var c2 = 2 * c1;
        var c3 = 3 * c1;
        var c4 = 4 * c1;
        var length = (nuint)paddedLength;
        var vectors = Vector128.IsHardwareAccelerated && !Resampler.TestForceScalar;
        nuint i = 0;
        if (vectors && Vector512.IsHardwareAccelerated && length >= (nuint)Vector512<TKey>.Count)
        {
            i = SortColumnsVectors<TKey, Vector512<TKey>, Lanes512<TKey>>(ref r0, ref r1, ref r2, ref r3, ref r4, ref s0, length);
        }
        else if (vectors && Vector256.IsHardwareAccelerated && length >= (nuint)Vector256<TKey>.Count)
        {
            i = SortColumnsVectors<TKey, Vector256<TKey>, Lanes256<TKey>>(ref r0, ref r1, ref r2, ref r3, ref r4, ref s0, length);
        }
        else if (vectors && length >= (nuint)Vector128<TKey>.Count)
        {
            i = SortColumnsVectors<TKey, Vector128<TKey>, Lanes128<TKey>>(ref r0, ref r1, ref r2, ref r3, ref r4, ref s0, length);
        }

        for (; i < length; i++)
        {
            SortColumn<TKey, TKey, ScalarLanes<TKey>>(ref r0, ref r1, ref r2, ref r3, ref r4, ref s0, i, length);
        }

        var count = (nuint)output.Length;
        i = 0;
        if (vectors && Vector512.IsHardwareAccelerated && count >= (nuint)Vector512<TKey>.Count)
        {
            i = Median25Vectors<TKey, Vector512<TKey>, Lanes512<TKey>>(ref s0, ref s1, ref s2, ref s3, ref s4, ref o, count, c1);
        }
        else if (vectors && Vector256.IsHardwareAccelerated && count >= (nuint)Vector256<TKey>.Count)
        {
            i = Median25Vectors<TKey, Vector256<TKey>, Lanes256<TKey>>(ref s0, ref s1, ref s2, ref s3, ref s4, ref o, count, c1);
        }
        else if (vectors && count >= (nuint)Vector128<TKey>.Count)
        {
            i = Median25Vectors<TKey, Vector128<TKey>, Lanes128<TKey>>(ref s0, ref s1, ref s2, ref s3, ref s4, ref o, count, c1);
        }

        for (; i < count; i++)
        {
            ScalarLanes<TKey>.Store(Median25<TKey, TKey, ScalarLanes<TKey>>(ref s0, ref s1, ref s2, ref s3, ref s4, i, c1, c2, c3, c4), ref o, i);
        }
    }

    /// <summary>The reference of <see cref="SelectMedian25"/>: the 25 keys of every window are sorted.</summary>
    internal static void SelectMedian25Scalar<TKey>(ReadOnlySpan<TKey> keys, ReadOnlySpan<int> rows, int paddedLength, Span<TKey> output, int channels)
        where TKey : unmanaged, IBinaryInteger<TKey>
    {
        Span<TKey> window = stackalloc TKey[25];
        for (var i = 0; i < output.Length; i++)
        {
            for (var j = 0; j < 5; j++)
            {
                var row = keys.Slice(rows[j], paddedLength);
                for (var k = 0; k < 5; k++)
                {
                    window[(5 * j) + k] = row[i + (k * channels)];
                }
            }

            window.Sort();
            output[i] = window[12];
        }
    }

    /// <summary>Sorts whole vectors of columns, the last one overlapping the one before it. Returns the number of columns sorted.</summary>
    private static nuint SortColumnsVectors<TKey, TVector, TLanes>(ref TKey r0, ref TKey r1, ref TKey r2, ref TKey r3, ref TKey r4, ref TKey sorted, nuint length)
        where TKey : unmanaged
        where TVector : struct
        where TLanes : struct, ILanes<TKey, TVector>
    {
        var count = (nuint)TLanes.Count;
        var last = length - count;
        nuint i = 0;
        while (true)
        {
            SortColumn<TKey, TVector, TLanes>(ref r0, ref r1, ref r2, ref r3, ref r4, ref sorted, i, length);
            if (i == last)
                break;

            i = Math.Min(i + count, last);
        }

        return length;
    }

    /// <summary>Sorts the keys at <paramref name="i"/> of 5 rows (9 exchanges) into the 5 rows of <paramref name="sorted"/>, of <paramref name="length"/> keys each.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SortColumn<TKey, TValue, TLanes>(ref TKey r0, ref TKey r1, ref TKey r2, ref TKey r3, ref TKey r4, ref TKey sorted, nuint i, nuint length)
        where TKey : unmanaged
        where TValue : struct
        where TLanes : struct, ILanes<TKey, TValue>
    {
        var v0 = TLanes.Load(ref r0, i);
        var v1 = TLanes.Load(ref r1, i);
        var v2 = TLanes.Load(ref r2, i);
        var v3 = TLanes.Load(ref r3, i);
        var v4 = TLanes.Load(ref r4, i);
        Exchange<TKey, TValue, TLanes>(ref v0, ref v1);
        Exchange<TKey, TValue, TLanes>(ref v3, ref v4);
        Exchange<TKey, TValue, TLanes>(ref v2, ref v4);
        Exchange<TKey, TValue, TLanes>(ref v2, ref v3);
        Exchange<TKey, TValue, TLanes>(ref v0, ref v3);
        Exchange<TKey, TValue, TLanes>(ref v0, ref v2);
        Exchange<TKey, TValue, TLanes>(ref v1, ref v4);
        Exchange<TKey, TValue, TLanes>(ref v1, ref v3);
        Exchange<TKey, TValue, TLanes>(ref v1, ref v2);
        TLanes.Store(v0, ref sorted, i);
        TLanes.Store(v1, ref sorted, i + length);
        TLanes.Store(v2, ref sorted, i + (2 * length));
        TLanes.Store(v3, ref sorted, i + (3 * length));
        TLanes.Store(v4, ref sorted, i + (4 * length));
    }

    /// <summary>Selects whole vectors of medians, the last one overlapping the one before it. Returns the number of keys set.</summary>
    private static nuint Median25Vectors<TKey, TVector, TLanes>(ref TKey s0, ref TKey s1, ref TKey s2, ref TKey s3, ref TKey s4, ref TKey output, nuint length, nuint channels)
        where TKey : unmanaged
        where TVector : struct
        where TLanes : struct, ILanes<TKey, TVector>
    {
        var count = (nuint)TLanes.Count;
        var last = length - count;
        nuint i = 0;
        while (true)
        {
            TLanes.Store(Median25<TKey, TVector, TLanes>(ref s0, ref s1, ref s2, ref s3, ref s4, i, channels, 2 * channels, 3 * channels, 4 * channels), ref output, i);
            if (i == last)
                break;

            i = Math.Min(i + count, last);
        }

        return length;
    }

    /// <summary>
    /// The median of the 25 keys <c>s_k[i + j c]</c> of 5 sorted columns (<c>s_0</c> holds the smallest key of each column).
    /// The network was found by pruning a sorting network as long as it selected the median of every input of zeros and
    /// ones with sorted columns (6^5 inputs): by the 0-1 principle, it selects the median of any keys with sorted columns.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TValue Median25<TKey, TValue, TLanes>(ref TKey s0, ref TKey s1, ref TKey s2, ref TKey s3, ref TKey s4, nuint i, nuint c1, nuint c2, nuint c3, nuint c4)
        where TKey : unmanaged
        where TValue : struct
        where TLanes : struct, ILanes<TKey, TValue>
    {
        var v0x0 = TLanes.Load(ref s0, i);
        var v1x0 = TLanes.Load(ref s0, i + c1);
        var v2x0 = TLanes.Load(ref s0, i + c2);
        var v3x0 = TLanes.Load(ref s0, i + c3);
        var v4x0 = TLanes.Load(ref s0, i + c4);
        var v5x0 = TLanes.Load(ref s1, i);
        var v6x0 = TLanes.Load(ref s1, i + c1);
        var v7x0 = TLanes.Load(ref s1, i + c2);
        var v8x0 = TLanes.Load(ref s1, i + c3);
        var v9x0 = TLanes.Load(ref s1, i + c4);
        var v10x0 = TLanes.Load(ref s2, i);
        var v11x0 = TLanes.Load(ref s2, i + c1);
        var v12x0 = TLanes.Load(ref s2, i + c2);
        var v13x0 = TLanes.Load(ref s2, i + c3);
        var v14x0 = TLanes.Load(ref s2, i + c4);
        var v15x0 = TLanes.Load(ref s3, i);
        var v16x0 = TLanes.Load(ref s3, i + c1);
        var v17x0 = TLanes.Load(ref s3, i + c2);
        var v18x0 = TLanes.Load(ref s3, i + c3);
        var v19x0 = TLanes.Load(ref s3, i + c4);
        var v20x0 = TLanes.Load(ref s4, i);
        var v21x0 = TLanes.Load(ref s4, i + c1);
        var v22x0 = TLanes.Load(ref s4, i + c2);
        var v23x0 = TLanes.Load(ref s4, i + c3);
        var v24x0 = TLanes.Load(ref s4, i + c4);
        var v2x1 = TLanes.Min(v2x0, v3x0);
        var v3x1 = TLanes.Max(v2x0, v3x0);
        var v0x1 = TLanes.Min(v0x0, v3x1);
        var v3x2 = TLanes.Max(v0x0, v3x1);
        var v1x1 = TLanes.Min(v1x0, v3x2);
        var v3x3 = TLanes.Max(v1x0, v3x2);
        var v5x1 = TLanes.Min(v5x0, v6x0);
        var v6x1 = TLanes.Max(v5x0, v6x0);
        var v7x1 = TLanes.Min(v7x0, v9x0);
        var v9x1 = TLanes.Max(v7x0, v9x0);
        var v7x2 = TLanes.Min(v7x1, v8x0);
        var v8x1 = TLanes.Max(v7x1, v8x0);
        var v5x2 = TLanes.Min(v5x1, v8x1);
        var v8x2 = TLanes.Max(v5x1, v8x1);
        var v6x2 = TLanes.Min(v6x1, v9x1);
        var v9x2 = TLanes.Max(v6x1, v9x1);
        var v6x3 = TLanes.Min(v6x2, v8x2);
        var v8x3 = TLanes.Max(v6x2, v8x2);
        var v10x1 = TLanes.Min(v10x0, v11x0);
        var v11x1 = TLanes.Max(v10x0, v11x0);
        var v13x1 = TLanes.Min(v13x0, v14x0);
        var v14x1 = TLanes.Max(v13x0, v14x0);
        var v12x1 = TLanes.Min(v12x0, v14x1);
        var v14x2 = TLanes.Max(v12x0, v14x1);
        var v12x2 = TLanes.Min(v12x1, v13x1);
        var v13x2 = TLanes.Max(v12x1, v13x1);
        var v10x2 = TLanes.Min(v10x1, v13x2);
        var v13x3 = TLanes.Max(v10x1, v13x2);
        var v11x2 = TLanes.Min(v11x1, v14x2);
        var v14x3 = TLanes.Max(v11x1, v14x2);
        var v15x1 = TLanes.Min(v15x0, v16x0);
        var v16x1 = TLanes.Max(v15x0, v16x0);
        var v17x1 = TLanes.Min(v17x0, v19x0);
        var v19x1 = TLanes.Max(v17x0, v19x0);
        var v15x2 = TLanes.Min(v15x1, v17x1);
        var v17x2 = TLanes.Max(v15x1, v17x1);
        var v16x2 = TLanes.Min(v16x1, v19x1);
        var v16x3 = TLanes.Min(v16x2, v18x0);
        var v18x1 = TLanes.Max(v16x2, v18x0);
        var v16x4 = TLanes.Min(v16x3, v17x2);
        var v17x3 = TLanes.Max(v16x3, v17x2);
        var v20x1 = TLanes.Min(v20x0, v21x0);
        var v21x1 = TLanes.Max(v20x0, v21x0);
        var v22x1 = TLanes.Min(v22x0, v24x0);
        var v24x1 = TLanes.Max(v22x0, v24x0);
        var v20x2 = TLanes.Min(v20x1, v22x1);
        var v22x2 = TLanes.Max(v20x1, v22x1);
        var v21x2 = TLanes.Min(v21x1, v24x1);
        var v21x3 = TLanes.Min(v21x2, v23x0);
        var v21x4 = TLanes.Min(v21x3, v22x2);
        var v1x2 = TLanes.Max(v0x1, v1x1);
        var v5x3 = TLanes.Max(v4x0, v5x2);
        var v8x4 = TLanes.Min(v8x3, v9x2);
        var v9x3 = TLanes.Max(v8x3, v9x2);
        var v14x4 = TLanes.Min(v14x3, v15x2);
        var v20x3 = TLanes.Min(v20x2, v21x4);
        var v21x5 = TLanes.Max(v20x2, v21x4);
        var v5x4 = TLanes.Min(v5x3, v7x2);
        var v7x3 = TLanes.Max(v5x3, v7x2);
        var v10x3 = TLanes.Max(v8x4, v10x2);
        var v9x4 = TLanes.Min(v9x3, v11x2);
        var v11x3 = TLanes.Max(v9x3, v11x2);
        var v12x3 = TLanes.Min(v12x2, v14x4);
        var v14x5 = TLanes.Max(v12x2, v14x4);
        var v9x5 = TLanes.Min(v9x4, v10x3);
        var v10x4 = TLanes.Max(v9x4, v10x3);
        var v13x4 = TLanes.Min(v13x3, v14x5);
        var v14x6 = TLanes.Max(v13x3, v14x5);
        var v5x5 = TLanes.Max(v1x2, v5x4);
        var v6x4 = TLanes.Max(v2x1, v6x3);
        var v3x4 = TLanes.Min(v3x3, v7x3);
        var v7x4 = TLanes.Max(v3x3, v7x3);
        var v9x6 = TLanes.Min(v9x5, v13x4);
        var v13x5 = TLanes.Max(v9x5, v13x4);
        var v10x5 = TLanes.Min(v10x4, v14x6);
        var v14x7 = TLanes.Max(v10x4, v14x6);
        var v16x5 = TLanes.Min(v16x4, v20x3);
        var v20x4 = TLanes.Max(v16x4, v20x3);
        var v17x4 = TLanes.Min(v17x3, v21x5);
        var v5x6 = TLanes.Max(v3x4, v5x5);
        var v10x6 = TLanes.Min(v10x5, v12x3);
        var v12x4 = TLanes.Max(v10x5, v12x3);
        var v11x4 = TLanes.Min(v11x3, v13x5);
        var v13x6 = TLanes.Max(v11x3, v13x5);
        var v6x5 = TLanes.Max(v5x6, v6x4);
        var v11x5 = TLanes.Min(v11x4, v12x4);
        var v12x5 = TLanes.Max(v11x4, v12x4);
        var v13x7 = TLanes.Min(v13x6, v14x7);
        var v17x5 = TLanes.Min(v17x4, v18x1);
        var v18x2 = TLanes.Max(v17x4, v18x1);
        var v10x7 = TLanes.Max(v6x5, v10x6);
        var v7x5 = TLanes.Min(v7x4, v11x5);
        var v11x6 = TLanes.Max(v7x4, v11x5);
        var v9x7 = TLanes.Max(v7x5, v9x6);
        var v11x7 = TLanes.Min(v11x6, v13x7);
        var v13x8 = TLanes.Max(v11x6, v13x7);
        var v18x3 = TLanes.Min(v18x2, v20x4);
        var v9x8 = TLanes.Min(v9x7, v10x7);
        var v10x8 = TLanes.Max(v9x7, v10x7);
        var v11x8 = TLanes.Min(v11x7, v12x5);
        var v12x6 = TLanes.Max(v11x7, v12x5);
        var v17x6 = TLanes.Min(v17x5, v18x3);
        var v18x4 = TLanes.Max(v17x5, v18x3);
        var v17x7 = TLanes.Max(v9x8, v17x6);
        var v10x9 = TLanes.Min(v10x8, v18x4);
        var v12x7 = TLanes.Min(v12x6, v16x5);
        var v13x9 = TLanes.Min(v13x8, v17x7);
        var v12x8 = TLanes.Max(v10x9, v12x7);
        var v11x9 = TLanes.Min(v11x8, v13x9);
        var v12x9 = TLanes.Max(v11x9, v12x8);
        return v12x9;
    }

    /// <summary>Selects whole vectors of keys, the last one overlapping the one before it. Returns the number of keys set: 0 when the row is shorter than a vector.</summary>
    private static int SelectRowVectors<TKey, TVector, TLanes>(ReadOnlySpan<TKey> top, ReadOnlySpan<TKey> middle, ReadOnlySpan<TKey> bottom, Span<TKey> output, int channels, int rank)
        where TKey : unmanaged
        where TVector : struct
        where TLanes : struct, ILanes<TKey, TVector>
    {
        var count = TLanes.Count;
        if (output.Length < count)
            return 0;

        ref var t = ref unsafe(MemoryMarshal.GetReference(top));
        ref var m = ref unsafe(MemoryMarshal.GetReference(middle));
        ref var b = ref unsafe(MemoryMarshal.GetReference(bottom));
        ref var o = ref unsafe(MemoryMarshal.GetReference(output));
        var c1 = (nuint)channels;
        var c2 = 2 * c1;
        var last = (nuint)(output.Length - count);
        nuint i = 0;
        if (rank == 4)
        {
            while (true)
            {
                var value = Median9<TKey, TVector, TLanes>(TLanes.Load(ref t, i), TLanes.Load(ref t, i + c1), TLanes.Load(ref t, i + c2), TLanes.Load(ref m, i), TLanes.Load(ref m, i + c1), TLanes.Load(ref m, i + c2), TLanes.Load(ref b, i), TLanes.Load(ref b, i + c1), TLanes.Load(ref b, i + c2));
                TLanes.Store(value, ref o, i);
                if (i == last)
                    break;

                i = Math.Min(i + (nuint)count, last);
            }
        }
        else
        {
            while (true)
            {
                var value = Select9<TKey, TVector, TLanes>(TLanes.Load(ref t, i), TLanes.Load(ref t, i + c1), TLanes.Load(ref t, i + c2), TLanes.Load(ref m, i), TLanes.Load(ref m, i + c1), TLanes.Load(ref m, i + c2), TLanes.Load(ref b, i), TLanes.Load(ref b, i + c1), TLanes.Load(ref b, i + c2), rank);
                TLanes.Store(value, ref o, i);
                if (i == last)
                    break;

                i = Math.Min(i + (nuint)count, last);
            }
        }

        return output.Length;
    }

    /// <summary>The median of 9 values: the 3 columns <c>(a, d, g)</c>, <c>(b, e, h)</c> and <c>(c, f, i)</c> are sorted first.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TValue Median9<TKey, TValue, TLanes>(TValue a, TValue b, TValue c, TValue d, TValue e, TValue f, TValue g, TValue h, TValue i)
        where TKey : unmanaged
        where TValue : struct
        where TLanes : struct, ILanes<TKey, TValue>
    {
        Sort3<TKey, TValue, TLanes>(ref a, ref d, ref g);
        Sort3<TKey, TValue, TLanes>(ref b, ref e, ref h);
        Sort3<TKey, TValue, TLanes>(ref c, ref f, ref i);
        var low = TLanes.Max(TLanes.Max(a, b), c);
        var high = TLanes.Min(TLanes.Min(g, h), i);
        return Median3<TKey, TValue, TLanes>(low, Median3<TKey, TValue, TLanes>(d, e, f), high);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sort3<TKey, TValue, TLanes>(ref TValue a, ref TValue b, ref TValue c)
        where TKey : unmanaged
        where TValue : struct
        where TLanes : struct, ILanes<TKey, TValue>
    {
        var low = TLanes.Min(a, b);
        var high = TLanes.Max(a, b);
        a = TLanes.Min(low, c);
        b = TLanes.Max(low, TLanes.Min(high, c));
        c = TLanes.Max(high, c);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TValue Median3<TKey, TValue, TLanes>(TValue a, TValue b, TValue c)
        where TKey : unmanaged
        where TValue : struct
        where TLanes : struct, ILanes<TKey, TValue>
        => TLanes.Max(TLanes.Min(a, b), TLanes.Min(TLanes.Max(a, b), c));

    /// <summary>The value of rank <paramref name="rank"/> of 9 values, sorted by a network of 25 exchanges.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TValue Select9<TKey, TValue, TLanes>(TValue v0, TValue v1, TValue v2, TValue v3, TValue v4, TValue v5, TValue v6, TValue v7, TValue v8, int rank)
        where TKey : unmanaged
        where TValue : struct
        where TLanes : struct, ILanes<TKey, TValue>
    {
        Exchange<TKey, TValue, TLanes>(ref v0, ref v3);
        Exchange<TKey, TValue, TLanes>(ref v1, ref v7);
        Exchange<TKey, TValue, TLanes>(ref v2, ref v5);
        Exchange<TKey, TValue, TLanes>(ref v4, ref v8);
        Exchange<TKey, TValue, TLanes>(ref v0, ref v7);
        Exchange<TKey, TValue, TLanes>(ref v2, ref v4);
        Exchange<TKey, TValue, TLanes>(ref v3, ref v8);
        Exchange<TKey, TValue, TLanes>(ref v5, ref v6);
        Exchange<TKey, TValue, TLanes>(ref v0, ref v2);
        Exchange<TKey, TValue, TLanes>(ref v1, ref v3);
        Exchange<TKey, TValue, TLanes>(ref v4, ref v5);
        Exchange<TKey, TValue, TLanes>(ref v7, ref v8);
        Exchange<TKey, TValue, TLanes>(ref v1, ref v4);
        Exchange<TKey, TValue, TLanes>(ref v3, ref v6);
        Exchange<TKey, TValue, TLanes>(ref v5, ref v7);
        Exchange<TKey, TValue, TLanes>(ref v0, ref v1);
        Exchange<TKey, TValue, TLanes>(ref v2, ref v4);
        Exchange<TKey, TValue, TLanes>(ref v3, ref v5);
        Exchange<TKey, TValue, TLanes>(ref v6, ref v8);
        Exchange<TKey, TValue, TLanes>(ref v2, ref v3);
        Exchange<TKey, TValue, TLanes>(ref v4, ref v5);
        Exchange<TKey, TValue, TLanes>(ref v6, ref v7);
        Exchange<TKey, TValue, TLanes>(ref v1, ref v2);
        Exchange<TKey, TValue, TLanes>(ref v3, ref v4);
        Exchange<TKey, TValue, TLanes>(ref v5, ref v6);
        return rank switch
        {
            0 => v0,
            1 => v1,
            2 => v2,
            3 => v3,
            4 => v4,
            5 => v5,
            6 => v6,
            7 => v7,
            _ => v8,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Exchange<TKey, TValue, TLanes>(ref TValue a, ref TValue b)
        where TKey : unmanaged
        where TValue : struct
        where TLanes : struct, ILanes<TKey, TValue>
    {
        var low = TLanes.Min(a, b);
        b = TLanes.Max(a, b);
        a = low;
    }

    /// <summary>The operations of the network, on single keys or on vectors of keys.</summary>
    private interface ILanes<TKey, TValue>
        where TKey : unmanaged
        where TValue : struct
    {
        static abstract int Count { get; }

        static abstract TValue Load(ref TKey source, nuint index);

        static abstract void Store(TValue value, ref TKey destination, nuint index);

        static abstract TValue Min(TValue left, TValue right);

        static abstract TValue Max(TValue left, TValue right);
    }

    private readonly struct ScalarLanes<TKey> : ILanes<TKey, TKey>
        where TKey : unmanaged, IBinaryInteger<TKey>
    {
        public static int Count => 1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TKey Load(ref TKey source, nuint index) => unsafe(Unsafe.Add(ref source, index));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(TKey value, ref TKey destination, nuint index)
        {
            unsafe { Unsafe.Add(ref destination, index) = value; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TKey Min(TKey left, TKey right) => left < right ? left : right;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TKey Max(TKey left, TKey right) => left > right ? left : right;
    }

    private readonly struct Lanes128<TKey> : ILanes<TKey, Vector128<TKey>>
        where TKey : unmanaged
    {
        public static int Count => Vector128<TKey>.Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<TKey> Load(ref TKey source, nuint index) => unsafe(Vector128.LoadUnsafe(ref source, index));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(Vector128<TKey> value, ref TKey destination, nuint index)
        {
            unsafe { value.StoreUnsafe(ref destination, index); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<TKey> Min(Vector128<TKey> left, Vector128<TKey> right) => Vector128.Min(left, right);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<TKey> Max(Vector128<TKey> left, Vector128<TKey> right) => Vector128.Max(left, right);
    }

    private readonly struct Lanes256<TKey> : ILanes<TKey, Vector256<TKey>>
        where TKey : unmanaged
    {
        public static int Count => Vector256<TKey>.Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<TKey> Load(ref TKey source, nuint index) => unsafe(Vector256.LoadUnsafe(ref source, index));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(Vector256<TKey> value, ref TKey destination, nuint index)
        {
            unsafe { value.StoreUnsafe(ref destination, index); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<TKey> Min(Vector256<TKey> left, Vector256<TKey> right) => Vector256.Min(left, right);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<TKey> Max(Vector256<TKey> left, Vector256<TKey> right) => Vector256.Max(left, right);
    }

    private readonly struct Lanes512<TKey> : ILanes<TKey, Vector512<TKey>>
        where TKey : unmanaged
    {
        public static int Count => Vector512<TKey>.Count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<TKey> Load(ref TKey source, nuint index) => unsafe(Vector512.LoadUnsafe(ref source, index));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(Vector512<TKey> value, ref TKey destination, nuint index)
        {
            unsafe { value.StoreUnsafe(ref destination, index); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<TKey> Min(Vector512<TKey> left, Vector512<TKey> right) => Vector512.Min(left, right);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<TKey> Max(Vector512<TKey> left, Vector512<TKey> right) => Vector512.Max(left, right);
    }
}
