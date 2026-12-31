using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The parallelism of the tiles of a grid of a file of the HEIF family: with several workers
/// (<see cref="ImageConfiguration.MaxDegreeOfParallelism"/>), up to that many tiles are decoded, or encoded, at
/// once, and the result and the errors are those of one worker.
/// </summary>
internal static class HeifGridTiles
{
    // The limits of the trackers of the tiles that workers decode, which only record the hidden pixels: the input charges them
    // in the order of the tiles, so that a limit fails as in a sequential decoding
    private static readonly ImageResourceLimits HiddenPixelsRecording = new() { MaxTotalPixels = long.MaxValue };

    /// <summary>
    /// Gets the number of workers of a grid: several workers for at least two tiles and
    /// <see cref="RowBands.MinPixelsForParallelism"/> samples, at most one per tile.
    /// </summary>
    public static int GetWorkerCount(int maxDegreeOfParallelism, Size tileSize, int tileCount)
    {
        if (maxDegreeOfParallelism <= 1 || tileCount < 2 || (long)tileSize.Width * tileSize.Height * tileCount < RowBands.MinPixelsForParallelism)
            return 1;

        return Math.Min(maxDegreeOfParallelism, tileCount);
    }

    /// <summary>
    /// Creates the workers that decode <paramref name="tileCount"/> tiles of a grid, or <see langword="null"/> when one worker
    /// decodes them. The workers that have no tile share the operations on the decoded tiles.
    /// </summary>
    public static HeifGridWorkers? CreateWorkers(ImageCodecContext context, HeifCodedImage image, int tileCount)
        => GetWorkerCount(context, image, tileCount) is 1 ? null : new HeifGridWorkers(context.Configuration.EffectiveMaxDegreeOfParallelism);

    /// <summary>Gets the number of workers that decode the tiles of a coded image: one for an image that is one item.</summary>
    public static int GetWorkerCount(ImageCodecContext context, HeifCodedImage image)
        => GetWorkerCount(context, image, image.Tiles.Length);

    /// <summary>Gets the number of workers that decode <paramref name="tileCount"/> tiles of a coded image (a region): one for an image that is one item.</summary>
    public static int GetWorkerCount(ImageCodecContext context, HeifCodedImage image, int tileCount)
        => image.IsGrid ? GetWorkerCount(context.Configuration.EffectiveMaxDegreeOfParallelism, image.TileSize, tileCount) : 1;

    /// <summary>
    /// Decodes the tiles of a grid and hands them to <paramref name="consume"/>, one at a time and in the order of the
    /// tiles: <paramref name="consume"/> owns each decoded tile. <paramref name="charge"/>, <paramref name="prepare"/>,
    /// <paramref name="consume"/> and <paramref name="copy"/> run in turn, on one worker at a time
    /// (<see cref="HeifGridWorkers"/>), which alone uses the structure parser and the input tracker; <paramref name="decode"/> runs on the
    /// workers, with a tracker of its own whose hidden pixels and work are charged to the input once the turn of its tile comes.
    /// The errors are those of a sequential decoding: the error of the first tile that fails, after the tiles before it are
    /// consumed (a cancellation first). The decoded tiles that are not consumed are released.
    /// </summary>
    /// <remarks>
    /// A grid may list an item many times: a tile whose item was already placed is copied from there with
    /// <paramref name="copy"/>, when <paramref name="canCopy"/> allows it, instead of being decoded again.
    /// </remarks>
    /// <param name="context">The decoding context.</param>
    /// <param name="image">The grid.</param>
    /// <param name="charge">Charges the decoding of a tile, in the order of the tiles.</param>
    /// <param name="prepare">Reads what the decoding of a tile needs.</param>
    /// <param name="decode">Decodes a prepared tile, and checks it against the file.</param>
    /// <param name="release">Releases a decoded tile.</param>
    /// <param name="consume">Uses a decoded tile, and releases it.</param>
    /// <param name="canCopy">Whether the samples of the tile given first, which has the same item, are still there when the turn of the second one comes.</param>
    /// <param name="copy">Uses the samples of the tile given first for the second one.</param>
    /// <param name="workers">The workers of the grid (<see cref="CreateWorkers"/>), or <see langword="null"/> to decode the tiles on the calling thread.</param>
    /// <param name="sharesState">Whether a tile may be prepared while another one is not consumed; always when omitted.</param>
    /// <param name="selection">The indexes of the tiles to decode, in the order of the tiles (a region, <see cref="HeifGridWindow"/>); every tile when omitted.</param>
    public static void Decode<TPrepared, TDecoded>(
        ImageCodecContext context,
        HeifCodedImage image,
        Action<int> charge,
        Func<int, TPrepared> prepare,
        Func<TPrepared, InputResourceTracker, TDecoded> decode,
        Action<TDecoded> release,
        Action<int, TDecoded> consume,
        Func<int, int, bool> canCopy,
        Action<int, int> copy,
        HeifGridWorkers? workers,
        Func<int, int, bool>? sharesState = null,
        int[]? selection = null)
    {
        var tileCount = selection?.Length ?? image.Tiles.Length;

        // The last tile of each item that is placed
        var placed = new Dictionary<HeifItem, int>(ReferenceEqualityComparer.Instance);
        if (workers is null)
        {
            for (var i = 0; i < tileCount; i++)
            {
                var index = selection?[i] ?? i;
                if (TryGetSource(index, out var source))
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    copy(source, index);
                }
                else
                {
                    charge(index);
                    consume(index, decode(prepare(index), context.Tracker));
                }

                placed[image.Tiles[index]] = index;
            }

            return;
        }

        // The tiles that are prepared and not consumed, in their order: the ones that are decoded, and the ones that are copied
        // (whose source is a tile). A finished tile is consumed at once, so one tile per worker keeps the workers busy: with
        // more of them, the decoding is not faster and the memory grows
        var maxTilesAhead = workers.MaxDegreeOfParallelism;
        var ahead = new Queue<TileJob<TPrepared, TDecoded>>();
        var decodedAhead = 0;
        var firstAhead = -1;
        var next = 0;
        var isPreparing = true;

        workers.ReleaseTilesAhead = ReleaseTilesAhead;
        try
        {
            workers.Run(CanTakeTurn, UseTiles);
        }
        finally
        {
            workers.ReleaseTilesAhead = null;
            foreach (var tile in ahead)
            {
                tile.Release();
            }
        }

        // Whether the next tile is decoded
        bool CanTakeTurn() => ahead.TryPeek(out var tile) ? workers.IsSequential || tile.Source >= 0 || tile.IsCompleted : next < tileCount;

        // Uses the tiles in their order, until one that is not decoded yet
        void UseTiles()
        {
            while (true)
            {
                PrepareTiles();
                if (!ahead.TryPeek(out var tile))
                    return;

                if (tile.Source >= 0)
                {
                    ahead.Dequeue();
                    context.CancellationToken.ThrowIfCancellationRequested();
                    copy(tile.Source, tile.Index);
                    continue;
                }

                if (!workers.IsSequential && !tile.IsCompleted)
                    return;

                ahead.Dequeue();
                decodedAhead--;
                try
                {
                    charge(tile.Index);
                    if (!workers.IsSequential && tile.Error?.SourceException is ImageResourceLimitException)
                    {
                        // The memory of the other workers, or the budget of the tile, may be the reason: one worker decides
                        ReleaseTilesAhead();
                        tile.Reset();
                    }

                    if (!tile.IsCompleted)
                    {
                        tile.DecodeInTurn(prepare, context.Tracker);
                    }
                    else if (!context.Tracker.TryCommit(tile.Tracker!))
                    {
                        // The worker had less left than the tile has in its turn
                        tile.Reset();
                        tile.DecodeInTurn(prepare, context.Tracker);
                    }

                    if (tile.Error is { } error)
                    {
                        workers.Stop();
                        foreach (var other in ahead)
                        {
                            if (other.Error?.SourceException is OperationCanceledException)
                                other.Error.Throw();
                        }

                        error.Throw();
                    }

                    consume(tile.Index, tile.Take());
                }
                finally
                {
                    tile.Release();
                }
            }
        }

        // Prepares the next tiles, until one cannot be: its error is thrown in its turn
        void PrepareTiles()
        {
            while (isPreparing && next < tileCount)
            {
                var index = selection?[next] ?? next;
                if (TryGetSource(index, out var source))
                {
                    ahead.Enqueue(new TileJob<TPrepared, TDecoded>(index, source, decode, release));
                }
                else
                {
                    if (decodedAhead >= (workers.IsSequential ? 1 : maxTilesAhead) || (decodedAhead > 0 && sharesState is not null && !sharesState(firstAhead, index)))
                        return;

                    if (decodedAhead is 0)
                        firstAhead = index;

                    var tile = new TileJob<TPrepared, TDecoded>(index, source: -1, decode, release);
                    ahead.Enqueue(tile);
                    decodedAhead++;
                    if (!workers.IsSequential)
                    {
                        tile.Tracker = new InputResourceTracker(HiddenPixelsRecording, context.Tracker.Work.CreatePart());
                        isPreparing = tile.TryPrepare(prepare);
                        if (isPreparing)
                        {
                            workers.Add(tile);
                        }
                    }
                }

                placed[image.Tiles[index]] = index;
                next++;
            }
        }

        // Releases what the workers decoded ahead, which is decoded again one tile at a time, in turn
        void ReleaseTilesAhead()
        {
            workers.SwitchToSequential();
            isPreparing = true;
            foreach (var tile in ahead)
            {
                tile.Reset();
            }
        }

        bool TryGetSource(int index, out int source) => placed.TryGetValue(image.Tiles[index], out source) && canCopy(source, index);
    }

    // A tile that is prepared, then decoded by a worker
    private sealed class TileJob<TPrepared, TDecoded>(int index, int source, Func<TPrepared, InputResourceTracker, TDecoded> decode, Action<TDecoded> release) : HeifGridWorkers.Job
    {
        private TPrepared _prepared = default!;
        private TDecoded _decoded = default!;
        private bool _isPrepared;
        private bool _ownsDecoded;

        public int Index { get; } = index;

        // The tile whose samples are copied, or -1
        public int Source { get; } = source;

        public InputResourceTracker? Tracker { get; set; }

        public ExceptionDispatchInfo? Error { get; private set; }

        // Keeps the error of a tile that cannot be prepared
        public bool TryPrepare(Func<int, TPrepared> prepare)
        {
            try
            {
                _prepared = prepare(Index);
                _isPrepared = true;
            }
            catch (Exception ex)
            {
                Error = ExceptionDispatchInfo.Capture(ex);
                IsCompleted = true;
            }

            return _isPrepared;
        }

        public override void Run()
        {
            try
            {
                _decoded = decode(_prepared, Tracker!);
                _ownsDecoded = true;
            }
            catch (Exception ex)
            {
                Error = ExceptionDispatchInfo.Capture(ex);
            }
        }

        // Decodes the tile in its turn, as a sequential decoding does
        public void DecodeInTurn(Func<int, TPrepared> prepare, InputResourceTracker tracker)
        {
            if (!_isPrepared)
            {
                _prepared = prepare(Index);
                _isPrepared = true;
            }

            _decoded = decode(_prepared, tracker);
            _ownsDecoded = true;
        }

        // Gives the ownership of the decoded tile to the caller
        public TDecoded Take()
        {
            _ownsDecoded = false;
            return _decoded;
        }

        // Forgets the result of the decoding: the tile is to be decoded again
        public void Reset()
        {
            Release();
            Error = null;
            IsCompleted = false;
        }

        public void Release()
        {
            if (_ownsDecoded)
            {
                _ownsDecoded = false;
                release(_decoded);
            }

            _decoded = default!;
        }
    }
}
