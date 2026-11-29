using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The prepared state of a median filter (<see cref="MedianFilter"/>): the radius, the edge rule, the sample keys of the
/// pixel format, the row bands and the scratch of each worker. One plan serves every frame of an image.
/// </summary>
/// <remarks>
/// A worker keeps, in rentals charged to the scope of the image before any pixel changes, the keys of the rows of its band
/// that the window reads (a ring as tall as the window), of the rows it reads above and below its band (the halos, loaded
/// before any row is rewritten), of the output row, and one histogram per sample of a pixel (two trees of 16 bits for
/// 32-bit keys), none when a network selects the keys (<see cref="UsesSortingNetwork"/>). The workers share the tables of
/// the ranks of 32-bit keys (768 KB), rented only when they fit in the allocation limit.
/// </remarks>
internal sealed class MedianPlan : IDisposable
{
    /// <summary>The number of counters of a tree of 16-bit keys: 16 per level of 4 bits.</summary>
    internal const int WideTreeLength = 16 + 256 + 4096 + 65536;

    /// <summary>The number of slots of the hash table of the ranked keys (<see cref="MedianFilter"/>): twice the number of keys.</summary>
    internal const int RankSlotCount = 1 << 17;

    /// <summary>The largest number of distinct keys that <see cref="MedianFilter"/> ranks: the keys of a tree of 16 bits.</summary>
    internal const int MaxRankedKeys = 1 << 16;

    private PooledBuffer?[] _keys = [];
    private PooledBuffer?[] _counts = [];
    private PooledBuffer? _ranks;

    /// <summary>Initializes a new instance of the <see cref="MedianPlan"/> class.</summary>
    /// <param name="radius">The number of pixels on each side of a pixel, positive.</param>
    /// <param name="edgeMode">The pixels read outside the image.</param>
    /// <param name="format">The pixel format.</param>
    /// <param name="size">The size of the frames.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of workers.</param>
    /// <param name="rank">The rank of the selected key among the keys of a window, from 0 (the smallest) to <c>Diameter^2 - 1</c> (the largest), or <see langword="null"/> for the median.</param>
    public MedianPlan(int radius, ConvolutionEdgeMode edgeMode, PixelFormat format, Size size, int maxDegreeOfParallelism = 1, int? rank = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(radius);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDegreeOfParallelism);
        Radius = radius;
        var count = ((2 * radius) + 1) * ((2 * radius) + 1);
        Rank = rank ?? ((count - 1) / 2);
        ArgumentOutOfRangeException.ThrowIfNegative(Rank, nameof(rank));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(Rank, count, nameof(rank));
        EdgeMode = edgeMode;
        Size = size;
        Channels = PixelFormats.GetComponentCount(format);
        KeyBits = format == PixelFormat.RgbaFloat ? 32 : PixelFormats.GetBitsPerComponent(format);
        Workers = RowBands.GetWorkerCount(size, maxDegreeOfParallelism);
        UsesSortingNetwork = (radius == 1 || (radius == 2 && Rank == 12) || (KeyBits == 8 && radius <= MaxBitSelectionRadius) || (KeyBits == 16 && radius <= MaxWideBitSelectionRadius)) && !Resampler.TestForceScalar;
    }

    /// <summary>
    /// Gets the largest radius whose 8-bit keys are selected a bit at a time (<see cref="MedianFilter.SelectBits"/>): beyond,
    /// the histograms are faster. With vectors of 256 bits or more, the largest radius the sums of 8 bits allow (a diameter
    /// of 31).
    /// </summary>
    private static int MaxBitSelectionRadius => Vector256.IsHardwareAccelerated ? 15 : 10;


    /// <summary>
    /// Gets the largest radius whose 16-bit keys are selected a bit at a time (<see cref="MedianFilter.SelectBits"/>): twice
    /// the bits and half the keys per vector of 8-bit keys, so the histograms are faster from a smaller radius, which grows
    /// with the width of the vectors (measured on Arm64 and x64).
    /// </summary>
    private static int MaxWideBitSelectionRadius => Vector512.IsHardwareAccelerated ? 10 : Vector256.IsHardwareAccelerated ? 7 : AdvSimd.IsSupported ? 5 : 4;

    /// <summary>Gets a value indicating whether the median of windows of 25 keys is selected by a network (<see cref="MedianFilter.SelectMedian25"/>).</summary>
    internal bool UsesMedian25 => UsesSortingNetwork && Radius == 2 && Rank == 12;

    /// <summary>Gets the number of pixels on each side of a pixel.</summary>
    public int Radius { get; }

    /// <summary>Gets the rank of the selected key among the sorted keys of a window, from 0: <c>(Diameter^2 - 1) / 2</c> for the median.</summary>
    public int Rank { get; }

    /// <summary>Gets the number of pixels of a side of the window, <c>2 Radius + 1</c>.</summary>
    public int Diameter => (2 * Radius) + 1;

    public ConvolutionEdgeMode EdgeMode { get; }

    /// <summary>Gets the size of the frames.</summary>
    public Size Size { get; }

    /// <summary>Gets the number of samples per pixel (alpha included).</summary>
    public int Channels { get; }

    /// <summary>Gets the number of bits of the sample keys: 8, 16 or 32 (<see cref="MedianFilter.ToKey"/>).</summary>
    public int KeyBits { get; }

    /// <summary>
    /// Gets a value indicating whether the key of every window is selected without histograms, many windows at a time in
    /// vectors: by a network of minimums and maximums for any rank of windows of 9 keys and the median of windows of 25 keys,
    /// and a bit at a time for the other ranks of 8-bit keys up to a radius of <see cref="MaxBitSelectionRadius"/> and of
    /// 16-bit keys up to a radius of <see cref="MaxWideBitSelectionRadius"/> (<see cref="MedianFilter.SelectBits"/>). <see cref="Resampler.TestForceScalar"/> keeps the histograms, which tests
    /// compare the networks with.
    /// </summary>
    public bool UsesSortingNetwork { get; }

    /// <summary>
    /// Gets the number of counters of the histogram of one sample: 16 per level of 4 bits of the keys, and two trees of
    /// 16 bits for 32-bit keys (<see cref="MedianFilter"/>).
    /// </summary>
    public int HistogramLength => KeyBits switch
    {
        8 => 16 + 256,
        16 => WideTreeLength,
        _ => 2 * WideTreeLength,
    };

    /// <summary>Gets the number of workers (and row bands) of each frame.</summary>
    public int Workers { get; }

    /// <summary>Gets the number of bytes of scratch storage rented by <see cref="Prepare"/> (pool capacity, as charged).</summary>
    public long ScratchBytes { get; private set; }

    /// <summary>Gets the number of keys of a padded row: the radius on each side.</summary>
    internal int PaddedLength => (Size.Width + (2 * Radius)) * Channels;

    /// <summary>Rents the scratch of every worker. Called once per operation, before any pixel changes.</summary>
    /// <exception cref="ImageResourceLimitException">The scratch exceeds the allocation limit; the plan must still be disposed.</exception>
    public void Prepare(AllocationScope scope)
    {
        var before = scope.LiveBytes;
        var paddedLength = ((long)Size.Width + (2L * Radius)) * Channels;

        // The ring and the two halos, then the output row; the network of 5x5 windows keeps 5 rows of sorted columns instead
        // of the output row
        var rowCount = (long)Diameter + (2L * Radius) + (UsesMedian25 ? 5 : 0);
        if (!CheckedSizes.TryMultiply(paddedLength, rowCount, out var rows) || !CheckedSizes.TryAdd(rows, (long)Size.Width * Channels, out var keys))
            throw CheckedSizes.CreateOverflowException(scope.Limits);

        var counts = UsesSortingNetwork ? 0 : (long)HistogramLength * Channels;
        _keys = new PooledBuffer?[Workers];
        _counts = new PooledBuffer?[Workers];
        for (var worker = 0; worker < Workers; worker++)
        {
            _keys[worker] = ResampleWeights.Rent<uint>(scope, keys);
            _counts[worker] = ResampleWeights.Rent<int>(scope, counts);
        }

        // The ranks of 32-bit keys, only when they fit: the split trees give the same keys without them
        if (KeyBits == 32 && !UsesSortingNetwork)
        {
            var rankBytes = scope.GetChargedSize((RankSlotCount + MaxRankedKeys) * sizeof(uint));
            if (CheckedSizes.TryAdd(scope.LiveBytes, rankBytes, out var live) && live <= scope.Limit)
            {
                _ranks = ResampleWeights.Rent<uint>(scope, RankSlotCount + MaxRankedKeys);
            }
        }

        ScratchBytes = scope.LiveBytes - before;
    }

    /// <summary>
    /// Gets or sets the number of levels of the trees that count the ranks of the keys of the frame being filtered
    /// (<see cref="MedianFilter"/>): 2 for at most 256 distinct keys, 4 for at most 65,536, 0 when the keys are not ranked.
    /// </summary>
    public int RankedLevels { get; set; }

    /// <summary>Gets a value indicating whether <see cref="Prepare"/> rented the tables of ranked keys (<see cref="GetRankedKeys"/>).</summary>
    public bool CanRankKeys => _ranks is not null;

    /// <summary>Gets the hash table of the ranked keys: each slot holds the rank of a key plus one, or 0 when it is empty.</summary>
    internal Span<int> GetRankSlots() => unsafe(MemoryMarshal.Cast<byte, int>(GetRanks()))[..RankSlotCount];

    /// <summary>Gets the distinct keys ranked by <see cref="MedianFilter"/>, in ascending order.</summary>
    internal Span<uint> GetRankedKeys() => unsafe(MemoryMarshal.Cast<byte, uint>(GetRanks())).Slice(RankSlotCount, MaxRankedKeys);

    /// <summary>
    /// Gets the key rows of a worker: the ring, the top halo, the bottom halo and the output row. A network
    /// (<see cref="UsesSortingNetwork"/>) stores keys of the size of the samples in the same rows, at the same indexes.
    /// </summary>
    public Span<uint> GetKeys(int worker) => unsafe(MemoryMarshal.Cast<byte, uint>((_keys[worker] ?? throw new ObjectDisposedException(nameof(MedianPlan))).Span));

    /// <summary>Gets the histograms of a worker (one per sample of a pixel), unused by a network (<see cref="UsesSortingNetwork"/>).</summary>
    public Span<int> GetCounts(int worker) => unsafe(MemoryMarshal.Cast<byte, int>((_counts[worker] ?? throw new ObjectDisposedException(nameof(MedianPlan))).Span));

    /// <summary>Gets the first row of a band.</summary>
    public int GetBandStart(int band) => RowBands.GetBandStart(Size.Height, band, Workers);

    /// <summary>Gets the image row read for row <paramref name="y"/>, which may be outside the image, or -1 when it reads zeros.</summary>
    public int MapRow(int y) => ConvolutionPlan.MapIndex(y, Size.Height, EdgeMode);

    /// <summary>Gets the image column read for column <paramref name="x"/>, which may be outside the image, or -1 when it reads zeros.</summary>
    public int MapColumn(int x) => ConvolutionPlan.MapIndex(x, Size.Width, EdgeMode);

    private Span<byte> GetRanks() => (_ranks ?? throw new InvalidOperationException("The keys are not ranked.")).Span;

    public void Dispose()
    {
        foreach (var buffer in _keys)
        {
            buffer?.Dispose();
        }

        foreach (var buffer in _counts)
        {
            buffer?.Dispose();
        }

        _ranks?.Dispose();
        _keys = [];
        _counts = [];
        _ranks = null;
    }
}
