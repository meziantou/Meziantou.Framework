namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Splits the lines (rows, or columns) of the blurs, the shadows and the filters of a drawing between workers.</summary>
/// <remarks>
/// <para>
/// A pass over a large area is split only where the lines do not depend on one another: a worker computes whole lines, each
/// with the operations of one worker in the same order (the running sums of a box blur start again on each line), and writes
/// them only. The results are those of one worker, bit for bit, whatever the number of workers and which one computes a line.
/// </para>
/// <para>
/// The lines are handed out by chunks, a few for each worker, which takes the next one when it is done: the workers finish
/// together even when some lines cost more, or some threads are slower. A pass by one worker allocates nothing.
/// </para>
/// </remarks>
internal static class EffectWorkers
{
    /// <summary>The number of chunks of lines per worker, when there are enough lines.</summary>
    private const int ChunksPerWorker = 4;

    /// <summary>The smallest number of pixels of a chunk: a smaller one costs too little to be handed to a thread.</summary>
    private const int MinPixelsPerChunk = 8 * 1024;

    private static readonly AsyncLocal<bool> TestIgnoreMinimumSizeValue = new();
    private static readonly AsyncLocal<Action<int>?> TestPassObserverValue = new();

    /// <summary>
    /// Gets or sets a value indicating whether the passes on the current asynchronous flow use the workers they are given
    /// whatever their size (at most one per line), by chunks of one line or a few: a test hook, for small images.
    /// </summary>
    internal static bool TestIgnoreMinimumSize
    {
        get => TestIgnoreMinimumSizeValue.Value;
        set => TestIgnoreMinimumSizeValue.Value = value;
    }

    /// <summary>Gets or sets a test hook called on the calling thread before each pass several workers share, with their number.</summary>
    internal static Action<int>? TestPassObserver
    {
        get => TestPassObserverValue.Value;
        set => TestPassObserverValue.Value = value;
    }

    /// <summary>
    /// Gets the number of workers of the passes over an area: the one of a shape of as many pixels
    /// (<see cref="DrawingSession.GetPaintWorkerCount"/>). An effect is a sequence of short passes, whose workers wait for one
    /// another: on a smaller area, or with fewer pixels per worker, they wait for longer than they compute on a busy machine.
    /// </summary>
    public static int GetWorkerCount(int width, int height, int maxDegreeOfParallelism)
    {
        if (maxDegreeOfParallelism <= 1 || width <= 0 || height <= 0)
            return 1;

        return TestIgnoreMinimumSize ? maxDegreeOfParallelism : DrawingSession.GetPaintWorkerCount(maxDegreeOfParallelism, (long)width * height);
    }

    /// <summary>Computes lines: all of them on the calling thread with one worker, else by chunks taken by the workers, the calling thread included.</summary>
    /// <param name="lines">The number of lines.</param>
    /// <param name="pixelsPerLine">The number of pixels of a line.</param>
    /// <param name="workers">The number of workers (<see cref="GetWorkerCount"/>), each of which has its own scratch.</param>
    /// <param name="state">What the callback works on.</param>
    /// <param name="compute">Computes the lines from its second argument (inclusive) to its third one (exclusive), with the scratch of the worker of the fourth one.</param>
    /// <remarks>Every chunk runs to its end or its failure, and the exception is the one of the first chunk that failed (a cancellation first).</remarks>
    public static void Run<TState>(int lines, int pixelsPerLine, int workers, TState state, Action<TState, int, int, int> compute)
    {
        if (workers > 1)
        {
            var linesPerChunk = TestIgnoreMinimumSize ? 1 : ((MinPixelsPerChunk - 1) / Math.Max(pixelsPerLine, 1)) + 1;
            var chunks = (int)Math.Min((long)workers * ChunksPerWorker, lines / linesPerChunk);
            if (chunks > 1)
            {
                RunChunks(lines, chunks, workers, state, compute);
                return;
            }
        }

        if (lines > 0)
        {
            compute(state, 0, lines, 0);
        }
    }

    // A method of its own: the closure is only allocated when several workers run
    private static void RunChunks<TState>(int lines, int chunks, int workers, TState state, Action<TState, int, int, int> compute)
    {
        TestPassObserver?.Invoke(Math.Min(workers, chunks));
        RowBands.RunParallelInItemOrder(chunks, workers, (chunk, worker) => compute(state, RowBands.GetBandStart(lines, chunk, chunks), RowBands.GetBandStart(lines, chunk + 1, chunks), worker));
    }
}
