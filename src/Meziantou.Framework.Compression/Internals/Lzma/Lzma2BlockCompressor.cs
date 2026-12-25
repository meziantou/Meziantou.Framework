using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Splits data into blocks that are compressed independently with LZMA2, on several threads, as the multithreaded encoder of
/// 7-Zip. The blocks are returned in their order, on the calling thread. The output only depends on the data, on the settings
/// and on the size of the blocks: not on the number of threads, nor on their timing.
/// </summary>
[SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "The constructor does not enable the workers on the browser")]
internal sealed class Lzma2BlockCompressor : IDisposable
{
    /// <summary>The default minimum length of the blocks whose matches are found on another thread: for a smaller block, the thread costs more than it saves.</summary>
    public const int DefaultMinMatchFinderThreadLength = 1 << 18;

    private readonly LzmaEncoderSettings _settings;
    private readonly long _blockSize;
    private readonly int _checkType;
    private readonly Action<Lzma2Block> _writeBlock;
    private readonly Func<Stream, Stream>? _createFilter;
    private readonly int _maxWorkers;
    private readonly int _minMatchFinderThreadLength;
    private readonly Lock _lock = new();
    private readonly AutoResetEvent? _completed;

    /// <summary>The blocks not returned yet, in their order. Only the calling thread uses it.</summary>
    private readonly Queue<Lzma2Block> _pending = new();

    /// <summary>The blocks no worker has started. Protected by the lock.</summary>
    private readonly Queue<Lzma2Block> _waiting = new();

    /// <summary>The encoders no worker uses: their tables are reused. Protected by the lock.</summary>
    private readonly Stack<Lzma2ChunkEncoder> _encoders = new();

    /// <summary>As <see cref="_encoders"/>, for the encoders that find the matches on another thread. Protected by the lock.</summary>
    private readonly Stack<Lzma2ChunkEncoder> _matchFinderThreadEncoders = new();

    /// <summary>The number of threads that can find the matches of a block, and that no block uses. Protected by the lock.</summary>
    private int _availableMatchFinderThreads;

    /// <summary>Whether the last block that is submitted ends the input: no other block needs the available threads. Protected by the lock.</summary>
    private bool _inputEnded;
    private readonly List<Task> _workers = [];
    private int _activeWorkers;

    /// <summary>The number of blocks of <see cref="_pending"/> that are not compressed. Protected by the lock.</summary>
    private int _uncompressedCount;

    /// <summary>The number of bytes of the compressed blocks of <see cref="_pending"/>, which wait for a previous block. Protected by the lock.</summary>
    private long _completedOutputLength;
    private readonly long _maxCompletedOutputLength;
    private volatile bool _canceled;

    private Lzma2Block? _current;

    /// <summary>Whether a block was submitted since the last time that no block was ready to be returned.</summary>
    private bool _hasSubmittedBlock;
    private ExceptionDispatchInfo? _exception;
    private bool _disposed;

    /// <param name="settings">The settings of the encoders.</param>
    /// <param name="blockSize">The number of bytes of data of each block.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads, or -1 for the number of processors.</param>
    /// <param name="checkType">The XZ check to compute for each block, or 0.</param>
    /// <param name="writeBlock">Receives each compressed block, in order, on the calling thread.</param>
    /// <param name="minMatchFinderThreadLength">The minimum length of the blocks whose matches are found on another thread.</param>
    /// <param name="memoryLimit">The approximate number of bytes to use with several threads, or <see langword="null"/> for half of the memory available to the process. At least 1 block is compressed, whatever the limit.</param>
    /// <param name="createFilter">Creates the stream that filters the data of a block, writes it to its argument, and leaves it open, or <see langword="null"/>. The check is the one of the data before the filter.</param>
    /// <param name="maxInputLength">The maximum length of the input when it is known: the threads that its blocks do not need help the other ones. It does not change the output.</param>
    public Lzma2BlockCompressor(LzmaEncoderSettings settings, long blockSize, int maxDegreeOfParallelism, int checkType, Action<Lzma2Block> writeBlock, int minMatchFinderThreadLength = DefaultMinMatchFinderThreadLength, long? memoryLimit = null, Func<Stream, Stream>? createFilter = null, long? maxInputLength = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSize);
        settings.Validate();
        _settings = settings.Clone();
        _blockSize = blockSize;
        _checkType = checkType;
        _writeBlock = writeBlock;
        _createFilter = createFilter;
        _minMatchFinderThreadLength = minMatchFinderThreadLength;

        var threads = maxDegreeOfParallelism is -1 ? Environment.ProcessorCount : maxDegreeOfParallelism;
        if (threads > 1 && !OperatingSystem.IsBrowser() && !OperatingSystem.IsWasi())
        {
            // As 7-Zip, the binary trees use 2 threads per block. When the number of threads is odd, a block has a single thread
            var useMatchFinderThread = blockSize >= minMatchFinderThreadLength && settings is { MatchFinder: LzmaMatchFinderKind.BinaryTree4, Mode: LzmaEncoderMode.Normal };
            (_maxWorkers, _maxCompletedOutputLength) = GetLimits(settings, blockSize, useMatchFinderThread ? (threads / 2) + (threads % 2) : threads, useMatchFinderThread, memoryLimit ?? (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2), hasFilter: createFilter is not null);
            if (maxInputLength is { } length)
            {
                _maxWorkers = (int)Math.Clamp((length / blockSize) + (length % blockSize != 0 ? 1 : 0), 1, _maxWorkers);
            }

            _availableMatchFinderThreads = useMatchFinderThread ? threads - _maxWorkers : 0;
            _completed = new AutoResetEvent(initialState: false);
        }
    }

    /// <summary>Gets the maximum number of blocks compressed at the same time.</summary>
    internal int MaxWorkers => _maxWorkers;

    /// <summary>
    /// Limits the number of blocks compressed at the same time to the ones that fit in <paramref name="memoryLimit"/>, but at
    /// least 1. The compressed blocks that wait for a previous one use the rest of the memory.
    /// </summary>
    internal static (int MaxWorkers, long MaxCompletedOutputLength) GetLimits(LzmaEncoderSettings settings, long blockSize, int maxWorkers, bool useMatchFinderThread, long memoryLimit, bool hasFilter = false)
    {
        // The input, the filtered input and the output of the block: the output is as large as the input when the data does not compress
        var memoryPerWorker = ((hasFilter ? 3 : 2) * blockSize) + Lzma2ChunkEncoder.GetMemoryUsage(settings, blockSize, useMatchFinderThread);

        // Another block is filled while the workers compress theirs
        var workers = (int)Math.Clamp((memoryLimit - blockSize) / memoryPerWorker, 1, maxWorkers);
        return (workers, Math.Max(0, memoryLimit - blockSize - (workers * memoryPerWorker)));
    }

    /// <summary>Compresses data, and returns the blocks that are ready.</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        while (WritePart(data, out var consumed))
        {
            data = data[consumed..];
        }
    }

    /// <summary>
    /// Returns a block that is ready or, when there is none, appends data to the current block. It waits for a block when a
    /// worker cannot start the next one, so the caller writes the block it returns to its destination before the next call.
    /// </summary>
    /// <param name="data">The data.</param>
    /// <param name="consumed">The number of bytes appended: the caller gives the others to the next call.</param>
    /// <returns><see langword="false"/> when there is nothing more to do.</returns>
    public bool WritePart(ReadOnlySpan<byte> data, out int consumed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _exception?.Throw();
        consumed = 0;
        if (_hasSubmittedBlock)
        {
            if (WriteNextBlock(waitForAll: false))
                return true;

            _hasSubmittedBlock = false;
        }

        if (data.IsEmpty)
            return false;

        _current ??= new Lzma2Block();
        consumed = (int)Math.Min(data.Length, _blockSize - _current.Input.Length);
        _current.Input.Write(data[..consumed]);
        if (_current.Input.Length == _blockSize)
        {
            Submit(isLast: false);
        }

        return true;
    }

    /// <summary>Ends the current block, and returns all the blocks.</summary>
    public void Flush()
    {
        while (FlushPart())
        {
        }
    }

    /// <summary>Ends the current block, then waits for the next block and returns it.</summary>
    /// <returns><see langword="false"/> when all the blocks are returned.</returns>
    public bool FlushPart()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _exception?.Throw();
        if (_current is not null)
        {
            Submit(isLast: true);
        }

        return WriteNextBlock(waitForAll: true);
    }

    private void Submit(bool isLast)
    {
        var block = _current!;
        _current = null;
        _hasSubmittedBlock = true;
        block.UncompressedLength = block.Input.Length;
        _pending.Enqueue(block);
        lock (_lock)
        {
            _uncompressedCount++;
            _inputEnded = isLast;
        }

        if (_completed is null || (isLast && _pending.Count is 1))
        {
            // There is no other block to compress at the same time
            Compress(block);
        }
        else
        {
            lock (_lock)
            {
                _waiting.Enqueue(block);
                if (_activeWorkers < _maxWorkers)
                {
                    _activeWorkers++;
                    _workers.RemoveAll(static task => task.IsCompleted);

                    // Dedicated threads: compressing a block takes too long for the thread pool, and the calling thread waits for it
                    _workers.Add(Task.Factory.StartNew(RunWorker, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default));
                }
            }
        }
    }

    private void RunWorker()
    {
        while (true)
        {
            Lzma2Block? block;
            lock (_lock)
            {
                if (!_waiting.TryDequeue(out block))
                {
                    _activeWorkers--;
                    return;
                }
            }

            Compress(block);
            _completed!.Set();
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Dispose disposes the encoders, which are reused")]
    private void Compress(Lzma2Block block)
    {
        Lzma2ChunkEncoder? encoder = null;
        var matchFinderThreadCount = 0;
        try
        {
            lock (_lock)
            {
                if (_availableMatchFinderThreads > 0 && block.Input.Length >= _minMatchFinderThreadLength)
                {
                    // The other blocks that can be compressed at the same time need a thread each
                    var reservedThreads = _inputEnded ? _waiting.Count : _maxWorkers - _activeWorkers;
                    matchFinderThreadCount = Math.Clamp(_availableMatchFinderThreads - reservedThreads, 1, LzmaMatchFinderThread.MaxThreadCount);
                    _availableMatchFinderThreads -= matchFinderThreadCount;
                }

                (matchFinderThreadCount > 0 ? _matchFinderThreadEncoders : _encoders).TryPop(out encoder);
            }

            if (_checkType != 0)
            {
                using var check = new XzFormat.Check(_checkType);
                for (var i = 0; i < block.Input.SegmentCount; i++)
                {
                    check.Append(block.Input.GetSegment(i));
                }

                block.Check = new byte[check.Size];
                check.GetValueAndReset(block.Check);
            }

            if (_createFilter is not null)
            {
                FilterInput(block);
            }

            encoder ??= new Lzma2ChunkEncoder(block.Output, _settings);
            encoder.Output = block.Output;
            encoder.EncodeBlock(block.Input, matchFinderThreadCount, () => _canceled);
            block.Input.Clear();
        }
        catch (Exception ex)
        {
            block.Exception = ExceptionDispatchInfo.Capture(ex);
        }

        lock (_lock)
        {
            if (encoder is not null)
            {
                (matchFinderThreadCount > 0 ? _matchFinderThreadEncoders : _encoders).Push(encoder);
            }

            _availableMatchFinderThreads += matchFinderThreadCount;

            block.IsCompleted = true;
            _uncompressedCount--;
            _completedOutputLength += block.Output.Length;
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The block disposes its input")]
    private void FilterInput(Lzma2Block block)
    {
        var filtered = new SegmentedBuffer();
        using (var filter = _createFilter!(filtered))
        {
            for (var i = 0; i < block.Input.SegmentCount; i++)
            {
                filter.Write(block.Input.GetSegment(i));
            }
        }

        block.Input.Dispose();
        block.Input = filtered;
    }

    /// <summary>
    /// Returns the first block if it is compressed. Otherwise, waits for it when all the blocks must be returned, or when no
    /// worker can start the next block. The compressed blocks that follow a slower one are kept in memory, up to a few blocks
    /// per worker and to the memory limit.
    /// </summary>
    /// <returns><see langword="false"/> when no block is returned.</returns>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "WriteBlock disposes the block")]
    private bool WriteNextBlock(bool waitForAll)
    {
        while (_pending.TryPeek(out var block))
        {
            bool isCompleted;
            bool canReturn;
            lock (_lock)
            {
                isCompleted = block.IsCompleted;
                canReturn = !waitForAll && _uncompressedCount <= _maxWorkers && _pending.Count <= _maxWorkers * 4 && _completedOutputLength <= _maxCompletedOutputLength;
            }

            if (isCompleted)
            {
                _pending.Dequeue();
                lock (_lock)
                {
                    _completedOutputLength -= block.Output.Length;
                }

                WriteBlock(block);
                return true;
            }

            if (canReturn)
                return false;

            _completed!.WaitOne();
        }

        return false;
    }

    private void WriteBlock(Lzma2Block block)
    {
        using (block)
        {
            try
            {
                block.Exception?.Throw();
                _writeBlock(block);
            }
            catch (Exception ex)
            {
                // The output misses a block: the next calls fail too
                _exception = ExceptionDispatchInfo.Capture(ex);
                throw;
            }
        }
    }

    /// <summary>Stops the workers and releases the memory. The blocks that are not returned yet are lost: call <see cref="Flush"/> before.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _canceled = true;
        lock (_lock)
        {
            _waiting.Clear();
        }

        Task.WaitAll(_workers);
        _current?.Dispose();
        foreach (var block in _pending)
        {
            block.Dispose();
        }

        foreach (var encoder in _encoders)
        {
            encoder.Dispose();
        }

        foreach (var encoder in _matchFinderThreadEncoders)
        {
            encoder.Dispose();
        }

        _completed?.Dispose();
    }
}
