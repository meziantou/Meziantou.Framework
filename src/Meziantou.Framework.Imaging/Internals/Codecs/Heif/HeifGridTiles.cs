using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The parallelism of the tiles of a grid of a file of the HEIF family: with several workers
/// (<see cref="ImageConfiguration.MaxDegreeOfParallelism"/>), up to that many consecutive tiles are decoded, or encoded, at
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

    /// <summary>Gets the number of workers that decode the tiles of a coded image: one for an image that is one item.</summary>
    public static int GetWorkerCount(ImageCodecContext context, HeifCodedImage image)
        => GetWorkerCount(context, image, image.Tiles.Length);

    /// <summary>Gets the number of workers that decode <paramref name="tileCount"/> tiles of a coded image (a region): one for an image that is one item.</summary>
    public static int GetWorkerCount(ImageCodecContext context, HeifCodedImage image, int tileCount)
        => image.IsGrid ? GetWorkerCount(context.Configuration.EffectiveMaxDegreeOfParallelism, image.TileSize, tileCount) : 1;

    /// <summary>
    /// Decodes the tiles of a grid and hands them to <paramref name="consume"/>, on the calling thread and in the order of the
    /// tiles: <paramref name="consume"/> owns each decoded tile. <paramref name="charge"/> and <paramref name="prepare"/> run on
    /// the calling thread, which alone uses the structure parser and the input tracker; <paramref name="decode"/> runs on the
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
    /// <param name="sharesBatch">Whether a tile may be decoded in the batch that starts at another one; every tile when omitted.</param>
    /// <param name="endBatch">Called on the calling thread once the tiles of a batch are consumed, before other tiles are decoded: it releases the tiles that <paramref name="consume"/> kept.</param>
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
        Func<int, int, bool>? sharesBatch = null,
        Action? endBatch = null,
        int[]? selection = null)
    {
        var tileCount = selection?.Length ?? image.Tiles.Length;
        var workers = GetWorkerCount(context, image, tileCount);

        // The last tile of each item that is placed
        var placed = new Dictionary<HeifItem, int>(ReferenceEqualityComparer.Instance);
        if (workers is 1)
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
                    endBatch?.Invoke();
                }

                placed[image.Tiles[index]] = index;
            }

            return;
        }

        // The tiles of a batch: the ones that are decoded, whose source is -1, and the ones that are copied
        var batch = new List<(int Index, int Source)>();
        var tiles = new TPrepared[workers];
        var decoded = new TDecoded[workers];
        var owned = new bool[workers];
        var trackers = new InputResourceTracker?[workers];
        var errors = new ExceptionDispatchInfo?[workers];
        var next = 0;
        while (next < tileCount)
        {
            // The batch ends at the first tile that cannot be prepared
            var count = 0;
            var first = -1;
            batch.Clear();
            while (next < tileCount)
            {
                var index = selection?[next] ?? next;
                if (TryGetSource(index, out var source))
                {
                    batch.Add((index, source));
                    placed[image.Tiles[index]] = index;
                    next++;
                    continue;
                }

                if (count == workers || (first >= 0 && sharesBatch is not null && !sharesBatch(first, index)))
                    break;

                if (first < 0)
                    first = index;

                batch.Add((index, -1));
                placed[image.Tiles[index]] = index;
                next++;
                count++;
                try
                {
                    tiles[count - 1] = prepare(index);
                }
                catch (Exception ex)
                {
                    errors[count - 1] = ExceptionDispatchInfo.Capture(ex);
                    break;
                }
            }

            try
            {
                for (var k = 0; k < count; k++)
                {
                    trackers[k] = new InputResourceTracker(HiddenPixelsRecording, context.Tracker.Work.CreatePart());
                }

                if (count > 0)
                {
                    RowBands.RunParallel(count, DecodeTile);
                }

                void DecodeTile(int k)
                {
                    if (errors[k] is not null)
                        return;

                    var tracker = trackers[k]!;
                    try
                    {
                        decoded[k] = decode(tiles[k], tracker);
                        owned[k] = true;
                    }
                    catch (Exception ex)
                    {
                        errors[k] = ExceptionDispatchInfo.Capture(ex);
                    }
                }

                for (var k = 0; k < count; k++)
                {
                    if (errors[k]?.SourceException is OperationCanceledException)
                        errors[k]!.Throw();
                }

                var slot = 0;
                foreach (var (index, source) in batch)
                {
                    if (source >= 0)
                    {
                        context.CancellationToken.ThrowIfCancellationRequested();
                        copy(source, index);
                        continue;
                    }

                    var k = slot++;
                    charge(index);
                    if (!context.Tracker.TryCommit(trackers[k]!))
                    {
                        // The worker had less left than the tile has in its turn
                        if (owned[k])
                            release(decoded[k]);

                        owned[k] = false;
                        errors[k] = null;
                        decoded[k] = decode(tiles[k], context.Tracker);
                        owned[k] = true;
                    }

                    errors[k]?.Throw();
                    owned[k] = false;
                    consume(index, decoded[k]);
                }

                endBatch?.Invoke();
            }
            finally
            {
                for (var k = 0; k < count; k++)
                {
                    if (owned[k])
                        release(decoded[k]);

                    owned[k] = false;
                    decoded[k] = default!;
                    tiles[k] = default!;
                    trackers[k] = null;
                    errors[k] = null;
                }
            }
        }

        bool TryGetSource(int index, out int source) => placed.TryGetValue(image.Tiles[index], out source) && canCopy(source, index);
    }
}
