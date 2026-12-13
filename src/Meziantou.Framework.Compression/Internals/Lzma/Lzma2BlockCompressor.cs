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
    private readonly int _maxWorkers;
    private readonly bool _useMatchFinderThread;
    private readonly int _minMatchFinderThreadLength;
    private readonly Lock _lock = new();
    private readonly AutoResetEvent? _completed;

    /// <summary>The blocks not returned yet, in their order. Only the calling thread uses it.</summary>
    private readonly Queue<Lzma2Block> _pending = new();

    /// <summary>The blocks no worker has started. Protected by the lock.</summary>
    private readonly Queue<Lzma2Block> _waiting = new();

    /// <summary>The encoders no worker uses: their tables are reused. Protected by the lock.</summary>
    private readonly Stack<Lzma2ChunkEncoder> _encoders = new();
    private readonly List<Task> _workers = [];
    private int _activeWorkers;

    /// <summary>The number of blocks of <see cref="_pending"/> that are not compressed. Protected by the lock.</summary>
    private int _uncompressedCount;

    /// <summary>The number of bytes of the compressed blocks of <see cref="_pending"/>, which wait for a previous block. Protected by the lock.</summary>
    private long _completedOutputLength;
    private readonly long _maxCompletedOutputLength;
    private volatile bool _canceled;

    private Lzma2Block? _current;
    private ExceptionDispatchInfo? _exception;
    private bool _disposed;

    /// <param name="settings">The settings of the encoders.</param>
    /// <param name="blockSize">The number of bytes of data of each block.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads, or -1 for the number of processors.</param>
    /// <param name="checkType">The XZ check to compute for each block, or 0.</param>
    /// <param name="writeBlock">Receives each compressed block, in order, on the calling thread.</param>
    /// <param name="minMatchFinderThreadLength">The minimum length of the blocks whose matches are found on another thread.</param>
    /// <param name="memoryLimit">The approximate number of bytes to use with several threads, or <see langword="null"/> for half of the memory available to the process. At least 1 block is compressed, whatever the limit.</param>
    public Lzma2BlockCompressor(LzmaEncoderSettings settings, long blockSize, int maxDegreeOfParallelism, int checkType, Action<Lzma2Block> writeBlock, int minMatchFinderThreadLength = DefaultMinMatchFinderThreadLength, long? memoryLimit = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSize);
        settings.Validate();
        _settings = settings.Clone();
        _blockSize = blockSize;
        _checkType = checkType;
        _writeBlock = writeBlock;
        _minMatchFinderThreadLength = minMatchFinderThreadLength;

        var threads = maxDegreeOfParallelism is -1 ? Environment.ProcessorCount : maxDegreeOfParallelism;
        if (threads > 1 && !OperatingSystem.IsBrowser() && !OperatingSystem.IsWasi())
        {
            // As 7-Zip, the binary trees use 2 threads per block
            _useMatchFinderThread = blockSize >= minMatchFinderThreadLength && settings is { MatchFinder: LzmaMatchFinderKind.BinaryTree4, Mode: LzmaEncoderMode.Normal };
            (_maxWorkers, _maxCompletedOutputLength) = GetLimits(settings, blockSize, _useMatchFinderThread ? threads / 2 : threads, _useMatchFinderThread, memoryLimit ?? (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2));
            _completed = new AutoResetEvent(initialState: false);
        }
    }

    /// <summary>
    /// Limits the number of blocks compressed at the same time to the ones that fit in <paramref name="memoryLimit"/>, but at
    /// least 1. The compressed blocks that wait for a previous one use the rest of the memory.
    /// </summary>
    internal static (int MaxWorkers, long MaxCompletedOutputLength) GetLimits(LzmaEncoderSettings settings, long blockSize, int maxWorkers, bool useMatchFinderThread, long memoryLimit)
    {
        var dictionarySize = (int)Math.Min(settings.DictionarySize, blockSize);

        // The input and the output of the block: the output is as large as the input when the data does not compress
        var memoryPerWorker = (2 * blockSize) + LzmaMatchFinder.GetMemoryUsage(settings.MatchFinder, dictionarySize) + (useMatchFinderThread ? LzmaMatchFinder.GetBufferMemoryUsage(dictionarySize) : 0);

        // Another block is filled while the workers compress theirs
        var workers = (int)Math.Clamp((memoryLimit - blockSize) / memoryPerWorker, 1, maxWorkers);
        return (workers, Math.Max(0, memoryLimit - blockSize - (workers * memoryPerWorker)));
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _exception?.Throw();
        while (!data.IsEmpty)
        {
            _current ??= new Lzma2Block();
            var count = (int)Math.Min(data.Length, _blockSize - _current.Input.Length);
            _current.Input.Write(data[..count]);
            data = data[count..];
            if (_current.Input.Length == _blockSize)
            {
                Submit(isLast: false);
            }
        }
    }

    /// <summary>Ends the current block, and returns all the blocks.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _exception?.Throw();
        if (_current is not null)
        {
            Submit(isLast: true);
        }

        WriteCompletedBlocks(waitForAll: true);
    }

    private void Submit(bool isLast)
    {
        var block = _current!;
        _current = null;
        block.UncompressedLength = block.Input.Length;
        _pending.Enqueue(block);
        lock (_lock)
        {
            _uncompressedCount++;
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

        WriteCompletedBlocks(waitForAll: false);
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
        try
        {
            lock (_lock)
            {
                _encoders.TryPop(out encoder);
            }

            encoder ??= new Lzma2ChunkEncoder(block.Output, _settings);
            encoder.Output = block.Output;
            encoder.EncodeBlock(block.Input, _useMatchFinderThread && block.Input.Length >= _minMatchFinderThreadLength, () => _canceled);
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
                _encoders.Push(encoder);
            }

            block.IsCompleted = true;
            _uncompressedCount--;
            _completedOutputLength += block.Output.Length;
        }
    }

    /// <summary>
    /// Returns the first blocks that are compressed, and waits until all of them are returned, or until a worker can start the
    /// next block. The compressed blocks that follow a slower one are kept in memory, up to a few blocks per worker and to the
    /// memory limit.
    /// </summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "WriteBlock disposes the blocks")]
    private void WriteCompletedBlocks(bool waitForAll)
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
            }
            else if (canReturn)
            {
                return;
            }
            else
            {
                _completed!.WaitOne();
            }
        }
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

        _completed?.Dispose();
    }
}
