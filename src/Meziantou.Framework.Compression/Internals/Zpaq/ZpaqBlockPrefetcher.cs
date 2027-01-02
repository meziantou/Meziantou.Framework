using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Decodes the next blocks on several threads, while the files are written in order by the thread that extracts them. The
/// blocks are independent, whereas a file can have fragments in many of them, and several files can share one.
/// </summary>
[SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "The caller does not use the class on the platforms without threads")]
internal sealed class ZpaqBlockPrefetcher : IDisposable
{
    private readonly ZpaqSource _source;
    private readonly long _maxMemoryUsage;
    private readonly int _maxPendingBlocks;
    private readonly IEnumerator<ZpaqDataBlock> _nextBlocks;
    private readonly List<Task> _workers = [];

    // Protected by the monitor of _scheduler
    private readonly object _scheduler = new();
    private readonly HashSet<ZpaqDataBlock> _startedBlocks = [];
    private readonly Queue<PendingBlock> _pendingBlocks = [];
    private ZpaqDataBlock? _nextBlock;
    private double _memoryUsage;
    private bool _isStopped;

    /// <param name="source">The data of the archive.</param>
    /// <param name="blocks">The blocks, in the order in which they are needed.</param>
    /// <param name="workerCount">The number of threads.</param>
    /// <param name="maxMemoryUsage">The number of bytes that the decoders and the blocks that are not read yet can use.</param>
    public ZpaqBlockPrefetcher(ZpaqSource source, IEnumerable<ZpaqDataBlock> blocks, int workerCount, long maxMemoryUsage)
    {
        _source = source;
        _maxMemoryUsage = maxMemoryUsage;
        _maxPendingBlocks = workerCount * 2;
        _nextBlocks = blocks.GetEnumerator();
        for (var i = 0; i < workerCount; i++)
        {
            _workers.Add(Task.Factory.StartNew(DecodeBlocks, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default));
        }
    }

    /// <summary>
    /// Takes a decoded block, or returns <see langword="null"/> when the caller must decode it: it was not started, or decoding it
    /// failed. The caller then reports the error at the fragment that has it, as when a single thread is used.
    /// </summary>
    public ZpaqDecodedBlock? Take(ZpaqDataBlock block)
    {
        lock (_scheduler)
        {
            if (_startedBlocks.Add(block) || !_pendingBlocks.Any(item => item.Block == block))
                return null;

            // The blocks that precede are not needed: their files are not extracted
            PendingBlock pendingBlock;
            while (true)
            {
                pendingBlock = _pendingBlocks.Dequeue();
                if (pendingBlock.Block == block)
                    break;

                pendingBlock.IsAbandoned = true;
                Release(pendingBlock);
            }

            pendingBlock.IsAwaited = true;
            Monitor.PulseAll(_scheduler);
            while (!pendingBlock.IsCompleted)
            {
                Monitor.Wait(_scheduler);
            }

            Release(pendingBlock);
            return pendingBlock.Result;
        }
    }

    private void DecodeBlocks()
    {
        while (TryStartBlock() is { } pendingBlock)
        {
            ZpaqDecodedBlock? result = null;
            try
            {
                result = ZpaqDecodedBlock.OpenAsync(_source, pendingBlock.Block, _maxMemoryUsage, async: false, CancellationToken.None).GetCompletedResult();
                if (result.MemoryUsage > _maxMemoryUsage || !TryReserve(pendingBlock, result.MemoryUsage))
                {
                    result.Dispose();
                    result = null;
                }

                result?.DecodeAll();
            }
            catch (Exception)
            {
                // Take returns null: the thread that extracts the files gets the error when it decodes the block
                result?.Dispose();
                result = null;
            }

            lock (_scheduler)
            {
                pendingBlock.Result = result;
                pendingBlock.IsCompleted = true;
                SetMemoryUsage(pendingBlock, result is null || pendingBlock.IsAbandoned ? 0 : pendingBlock.Block.Length);
                Monitor.PulseAll(_scheduler);
            }
        }
    }

    private PendingBlock? TryStartBlock()
    {
        lock (_scheduler)
        {
            while (true)
            {
                if (_isStopped)
                    return null;

                while (_nextBlock is null || _startedBlocks.Contains(_nextBlock))
                {
                    if (!_nextBlocks.MoveNext())
                        return null;

                    _nextBlock = _nextBlocks.Current;
                }

                if (_pendingBlocks.Count < _maxPendingBlocks && (_memoryUsage is 0 || _memoryUsage + _nextBlock.Length <= _maxMemoryUsage))
                {
                    var result = new PendingBlock(_nextBlock);
                    _startedBlocks.Add(_nextBlock);
                    _nextBlock = null;
                    _pendingBlocks.Enqueue(result);
                    SetMemoryUsage(result, result.Block.Length);
                    return result;
                }

                Monitor.Wait(_scheduler);
            }
        }
    }

    /// <summary>Waits for the memory of the decoder of a block, whose size is in its header.</summary>
    private bool TryReserve(PendingBlock pendingBlock, double memoryUsage)
    {
        lock (_scheduler)
        {
            // The files wait for this block, whereas the memory is used by the blocks that follow it: the extracting thread decodes it
            while (!_isStopped && !pendingBlock.IsAbandoned && _memoryUsage - pendingBlock.MemoryUsage + memoryUsage > _maxMemoryUsage)
            {
                if (pendingBlock.IsAwaited)
                    return false;

                Monitor.Wait(_scheduler);
            }

            if (_isStopped || pendingBlock.IsAbandoned)
                return false;

            SetMemoryUsage(pendingBlock, memoryUsage);
            return true;
        }
    }

    private void Release(PendingBlock pendingBlock)
    {
        if (pendingBlock.IsCompleted)
        {
            SetMemoryUsage(pendingBlock, 0);
        }

        Monitor.PulseAll(_scheduler);
    }

    private void SetMemoryUsage(PendingBlock pendingBlock, double value)
    {
        _memoryUsage += value - pendingBlock.MemoryUsage;
        pendingBlock.MemoryUsage = value;
    }

    /// <summary>Waits for the threads.</summary>
    public void Dispose()
    {
        lock (_scheduler)
        {
            _isStopped = true;
            Monitor.PulseAll(_scheduler);
        }

        Task.WaitAll(_workers);
        _nextBlocks.Dispose();
    }

    private sealed class PendingBlock(ZpaqDataBlock block)
    {
        public ZpaqDataBlock Block { get; } = block;

        public ZpaqDecodedBlock? Result { get; set; }

        public double MemoryUsage { get; set; }

        public bool IsCompleted { get; set; }

        /// <summary>Gets or sets a value indicating whether the thread that extracts the files waits for the block.</summary>
        public bool IsAwaited { get; set; }

        /// <summary>Gets or sets a value indicating whether the block is not needed anymore.</summary>
        public bool IsAbandoned { get; set; }
    }
}
