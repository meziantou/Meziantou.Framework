using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Finds the matches of every position of an input on other threads, ahead of the encoder. As the match finder updates its
/// tables the same way whether the encoder uses the matches of a position or not, the encoder gets the matches that
/// <see cref="LzmaMatchFinder"/> finds with a binary tree, whatever the number of threads.
/// </summary>
/// <remarks>
/// <para>
/// Each hash of 4 bytes has its own binary tree, and a position is in the tree of its hash only: the threads share the trees
/// out by their hash, and never use the same items of the tables. The hashes of 2 and 3 bytes are not in a tree: each thread
/// has its own copy of their small tables.
/// </para>
/// <para>
/// The positions are split into chunks of <see cref="ChunkSize"/> positions. A thread writes the matches of its positions of a
/// chunk to its own buffer, and the encoder reads each position from the buffer of its thread. The threads are at most
/// <see cref="ChunkCount"/> chunks ahead of the encoder, so the distance between two threads is limited too.
/// </para>
/// <para>
/// The threads have their own copy of the window, so that moving the data of one window does not need to wait for the encoder.
/// They wait for each other to fill it. Only a binary tree is worth it: the hash chains are much faster to update than to search.
/// </para>
/// </remarks>
[SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Lzma2BlockCompressor does not use threads on the browser")]
internal sealed class LzmaMatchFinderThread : IDisposable
{
    /// <summary>The maximum number of threads that are useful: with more threads, the encoder is slower than them.</summary>
    public const int MaxThreadCount = 3;

    private const int ChunkCount = 32;
    private const int ChunkSize = 1 << 12;

    /// <summary>The number of positions whose hash tables are read before their trees are searched: the processor then waits for several cache misses at the same time.</summary>
    private const int HeadBatchSize = 128;

    private const int InitialChunkLength = 1 << 14;

    /// <summary>The number of positions of the tree in addition to the dictionary: the largest distance between two threads.</summary>
    private const int TreeSlack = ChunkCount * ChunkSize;

    /// <summary>The approximate number of bytes that all the threads allocate, in addition to the tables and to the window.</summary>
    public const long ThreadsMemoryUsage = MaxThreadCount * ((ChunkCount * 2L * InitialChunkLength) + LzmaMatchFinder.SmallHashesLength + (TreeSlack * 2)) * sizeof(uint);

    private readonly LzmaEncoderSettings _settings;
    private readonly uint _normalizeLimit;
    private readonly List<Worker> _workers = [];

    /// <summary>The thread of each position of the chunks.</summary>
    private readonly byte[] _threads = new byte[ChunkCount * ChunkSize];
    private LzmaMatchFinder? _matchFinder;
    private int _threadCount;
    private int _startedCount;
    private Barrier? _barrier;
    private SegmentedBuffer? _input;
    private int _segmentIndex;
    private int _segmentOffset;
    private int _roundLength;
    private bool _isLastRound;
    private volatile bool _stopping;
    private ExceptionDispatchInfo? _exception;

    // The state of the encoder thread
    private int _chunk;
    private int _chunkPosition;

    /// <param name="settings">The settings of the encoder.</param>
    /// <param name="normalizeLimit">The position before which the positions are normalized. The tests use a small one.</param>
    public LzmaMatchFinderThread(LzmaEncoderSettings settings, uint normalizeLimit = LzmaMatchFinder.NormalizeLimit)
    {
        _settings = settings;
        _normalizeLimit = normalizeLimit;
    }

    /// <summary>Gets a value indicating whether the threads find the matches of an input: between <see cref="Start"/> and <see cref="Stop"/>.</summary>
    public bool IsRunning => _barrier is not null;

    /// <summary>Starts to find the matches of an input, which must not change until <see cref="Stop"/>.</summary>
    /// <param name="input">The input.</param>
    /// <param name="dictionarySize">The size of the dictionary.</param>
    /// <param name="threadCount">The number of threads, which does not change the matches.</param>
    public void Start(SegmentedBuffer input, int dictionarySize, int threadCount)
    {
        (threadCount, var treeSlack) = GetTreeSlack(input.Length, dictionarySize, threadCount);
        _threadCount = threadCount;
        _input = input;
        _segmentIndex = 0;
        _segmentOffset = 0;
        _roundLength = 0;
        _isLastRound = false;
        _stopping = false;
        _exception = null;
        _chunk = -1;
        _chunkPosition = ChunkSize;
        if (_matchFinder?.TryReset(dictionarySize, producer: null, input.Length, treeSlack) is not true)
        {
            _matchFinder?.Dispose();
            _matchFinder = null;
            _matchFinder = LzmaMatchFinder.Create(_settings, dictionarySize, keepBefore: 0, maxInputLength: input.Length, treeSlack: treeSlack);
        }

        while (_workers.Count < threadCount)
        {
            _workers.Add(new Worker(this, _workers.Count));
        }

        _startedCount = 0;
        _barrier = new Barrier(threadCount, _ => MoveToNextRound());
        while (_startedCount < threadCount)
        {
            _workers[_startedCount].Start();
            _startedCount++;
        }
    }

    /// <summary>Gets the number of threads that can insert positions in the same tree, and the number of positions that it needs in addition to the dictionary.</summary>
    internal static (int ThreadCount, int TreeSlack) GetTreeSlack(long inputLength, int dictionarySize, int threadCount)
    {
        // The dictionary of the match finder, which can be smaller than the one of the settings
        dictionarySize = Math.Min(dictionarySize, LzmaMatchFinder.GetMaxDictionarySize(LzmaMatchFinderKind.BinaryTree4));

        // A thread cannot write over the items of the tree that another one reads when the tree keeps all the positions
        if (threadCount is 1 || dictionarySize >= inputLength)
            return (threadCount, 0);

        return LzmaMatchFinder.SupportsTreeSlack(dictionarySize, TreeSlack) ? (threadCount, TreeSlack) : (1, 0);
    }

    /// <summary>Stops the threads, before or after the end of their input.</summary>
    public void Stop()
    {
        if (_barrier is null)
            return;

        _stopping = true;
        if (_startedCount < _threadCount)
        {
            // A thread failed to start: the other ones do not wait for it
            _barrier.RemoveParticipants(_threadCount - _startedCount);
        }

        for (var i = 0; i < _startedCount; i++)
        {
            _workers[i].Free.Release();
        }

        for (var i = 0; i < _startedCount; i++)
        {
            _workers[i].Task!.GetAwaiter().GetResult();
        }

        _barrier.Dispose();
        _barrier = null;
        _input = null;
    }

    /// <summary>Gets the matches of the next position, as <see cref="LzmaMatchFinder.GetMatches"/>.</summary>
    public int GetMatches(uint[] distances)
    {
        if (_chunkPosition == ChunkSize)
        {
            MoveToNextChunk();
        }

        var worker = _workers[_threads[(_chunk * ChunkSize) + _chunkPosition++]];
        var values = worker.Current;
        var position = worker.CurrentPosition;
        var count = (int)values[position];
        values.AsSpan(position + 1, count).CopyTo(distances);
        worker.CurrentPosition = position + 1 + count;
        return count;
    }

    /// <summary>Ignores the matches of the next positions.</summary>
    public void Skip(uint count)
    {
        for (; count != 0; count--)
        {
            if (_chunkPosition == ChunkSize)
            {
                MoveToNextChunk();
            }

            var worker = _workers[_threads[(_chunk * ChunkSize) + _chunkPosition++]];
            worker.CurrentPosition += 1 + (int)worker.Current[worker.CurrentPosition];
        }
    }

    private void MoveToNextChunk()
    {
        for (var i = 0; i < _threadCount; i++)
        {
            var worker = _workers[i];
            if (_chunk >= 0)
            {
                worker.Free.Release();
            }

            worker.Filled.Wait();
        }

        _exception?.Throw();
        _chunk = (_chunk + 1) % ChunkCount;
        _chunkPosition = 0;
        for (var i = 0; i < _threadCount; i++)
        {
            _workers[i].Current = _workers[i].Chunks[_chunk];
            _workers[i].CurrentPosition = 0;
        }
    }

    /// <summary>Moves the window after the positions that all the threads have inserted, and fills it. The threads wait for it.</summary>
    private void MoveToNextRound()
    {
        if (_stopping)
            return;

        var matchFinder = _matchFinder!;
        matchFinder.MovePositions(_roundLength);
        while (_segmentIndex < _input!.SegmentCount)
        {
            var segment = _input.GetSegment(_segmentIndex)[_segmentOffset..];
            var appended = matchFinder.Append(segment);
            if (appended < segment.Length)
            {
                _segmentOffset += appended;
                break;
            }

            _segmentIndex++;
            _segmentOffset = 0;
        }

        _isLastRound = _segmentIndex == _input.SegmentCount;
        _roundLength = _isLastRound ? matchFinder.Available : Math.Max(0, matchFinder.Available - LzmaConstants.MatchLenMax);

        var subValue = matchFinder.NormalizeBefore(_roundLength, _normalizeLimit);
        if (subValue != 0)
        {
            for (var i = 0; i < _threadCount; i++)
            {
                LzmaMatchFinder.NormalizeItems(_workers[i].SmallHashes, subValue);
            }
        }
    }

    public void Dispose()
    {
        Stop();
        _matchFinder?.Dispose();
        _matchFinder = null;
        foreach (var worker in _workers)
        {
            worker.Dispose();
        }
    }

    private sealed class Worker : IDisposable
    {
        private readonly LzmaMatchFinderThread _owner;
        private readonly int _index;
        private readonly LzmaMatchFinder.PositionHeads[] _heads = new LzmaMatchFinder.PositionHeads[HeadBatchSize];

        public Worker(LzmaMatchFinderThread owner, int index)
        {
            _owner = owner;
            _index = index;
            for (var i = 0; i < Chunks.Length; i++)
            {
                Chunks[i] = new uint[InitialChunkLength];
            }
        }

        /// <summary>The hash tables of 2 and 3 bytes.</summary>
        public uint[] SmallHashes { get; } = new uint[LzmaMatchFinder.SmallHashesLength];

        /// <summary>The matches of the positions of this thread, for each chunk.</summary>
        public uint[][] Chunks { get; } = new uint[ChunkCount][];

        public SemaphoreSlim Filled { get; private set; } = new(0);

        public SemaphoreSlim Free { get; private set; } = new(0);

        public Task? Task { get; private set; }

        // The state of the encoder thread
        public uint[] Current { get; set; } = [];

        public int CurrentPosition { get; set; }

        public void Start()
        {
            Filled.Dispose();
            Free.Dispose();
            Filled = new SemaphoreSlim(0);
            Free = new SemaphoreSlim(ChunkCount);

            // A dedicated thread: the encoder would wait for a thread of the pool that may not be available
            Task = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private void Run()
        {
            var barrier = _owner._barrier!;
            try
            {
                Array.Clear(SmallHashes);
                FindMatches(barrier);
            }
            catch (Exception ex)
            {
                // The encoder throws it when it needs the next chunk
                _owner._exception ??= ExceptionDispatchInfo.Capture(ex is BarrierPostPhaseException { InnerException: { } innerException } ? innerException : ex);
                _owner._stopping = true;
            }

            // The other threads do not wait for this one
            barrier.RemoveParticipant();
            Filled.Release();
        }

        private void FindMatches(Barrier barrier)
        {
            var chunkIndex = -1;
            var chunkPosition = ChunkSize;
            uint[] chunk = [];
            var length = 0;
            while (true)
            {
                barrier.SignalAndWait();
                if (_owner._stopping)
                    return;

                var matchFinder = _owner._matchFinder!;
                var maxValuesPerBatch = HeadBatchSize * matchFinder.MaxValuesPerPosition;
                var roundLength = _owner._roundLength;
                for (var i = 0; i < roundLength;)
                {
                    if (chunkPosition == ChunkSize)
                    {
                        if (chunkIndex >= 0)
                        {
                            Filled.Release();
                        }

                        Free.Wait();
                        if (_owner._stopping)
                            return;

                        chunkIndex = (chunkIndex + 1) % ChunkCount;
                        chunk = Chunks[chunkIndex];
                        chunkPosition = 0;
                        length = 0;
                    }

                    if (chunk.Length - length < maxValuesPerBatch)
                    {
                        Array.Resize(ref chunk, Math.Max(chunk.Length * 2, length + maxValuesPerBatch));
                        Chunks[chunkIndex] = chunk;
                    }

                    var count = Math.Min(Math.Min(HeadBatchSize, roundLength - i), ChunkSize - chunkPosition);
                    var threads = _index is 0 ? _owner._threads.AsSpan((chunkIndex * ChunkSize) + chunkPosition, count) : default;
                    length = matchFinder.FindTreeMatches(i, count, _index, _owner._threadCount, SmallHashes, _heads, threads, chunk, length);
                    i += count;
                    chunkPosition += count;
                }

                if (_owner._isLastRound)
                    return;
            }
        }

        public void Dispose()
        {
            Filled.Dispose();
            Free.Dispose();
        }
    }
}
