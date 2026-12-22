using System.Diagnostics.CodeAnalysis;
using System.IO.Hashing;
using System.Numerics;
using System.Runtime.ExceptionServices;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>
/// Encodes bzip2 data, as bzip2 does: the runs of 4 to 255 equal bytes are shortened, the blocks are compressed by
/// <see cref="BZip2BlockEncoder"/>, and the stream ends with its combined CRC when the encoder is disposed.
/// </summary>
/// <remarks>
/// The blocks can be compressed on several threads. They are written in their order, by the thread that writes to the encoder,
/// and the output does not depend on the number of threads.
/// </remarks>
[SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "The constructor does not enable the workers on the browser")]
internal sealed class BZip2EncoderStream : WriteOnlyStreamBase
{
    // The tables of the compression of a block of 100 kB: 4 bytes per position for the suffix array, as many for its temporary
    // arrays, 2 for the text, 2 for the symbols, and 1 for the last column. The size is doubled for the periodic blocks.
    private const int MemoryPerBlockSizeUnit = 2 * 13 * BZip2Constants.BlockSizeUnit;

    private readonly Stream _output;
    private readonly bool _leaveOpen;
    private readonly int _blockSize100k;
    private readonly bool _randomize;
    private readonly int _passes;
    private readonly int _maxBlockLength;
    private readonly BZip2BitWriter _writer = new();
    private readonly Crc32 _blockCrc = new(BZip2Constants.CrcParameters);
    private BZip2Block _block;
    private uint _streamCrc;
    private int _runByte = -1;
    private int _runLength;
    private bool _headerWritten;
    private ExceptionDispatchInfo? _failure;
    private bool _disposed;

    // The number of threads that compress blocks: the calling thread is one of them when it waits for a block
    private readonly int _maxThreads;

    /// <summary>The blocks not written yet, in their order. Only the calling thread uses it.</summary>
    private readonly Queue<BZip2Block> _pending = new();

    /// <summary>The blocks to fill again. Only the calling thread uses it.</summary>
    private readonly Stack<BZip2Block> _freeBlocks = new();

    /// <summary>Protects the fields below, and <see cref="BZip2Block.IsCompleted"/>. It is pulsed when a block is compressed.</summary>
    private readonly object _lock = new();
    private readonly Queue<BZip2Block> _waiting = new();
    private readonly Stack<BZip2BlockEncoder> _encoders = new();
    private readonly List<Task> _workers = [];
    private int _activeWorkers;

    /// <param name="output">The stream the compressed data are written to.</param>
    /// <param name="blockSize100k">The size of the blocks, in hundreds of kB (1 to 9).</param>
    /// <param name="leaveOpen">Whether <paramref name="output"/> stays open when the encoder is disposed.</param>
    /// <param name="randomize">Whether the blocks are randomized as bzip2 0.9.0 did (to test the decoders).</param>
    /// <param name="passes">The number of passes of 7-Zip (see <see cref="BZip2BlockEncoder"/>).</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads that compress blocks, or -1 for the number of processors.</param>
    public BZip2EncoderStream(Stream output, int blockSize100k, bool leaveOpen, bool randomize = false, int passes = 1, int maxDegreeOfParallelism = 1)
    {
        // The blocks are randomized before they are split
        if (randomize && passes > 1)
            throw new ArgumentException("The randomized blocks cannot be compressed with several passes.", nameof(passes));

        _output = output;
        _leaveOpen = leaveOpen;
        _blockSize100k = blockSize100k;
        _randomize = randomize;
        _passes = passes;
        _maxThreads = GetThreadCount(maxDegreeOfParallelism, blockSize100k);

        // As bzip2, the block ends when it has fewer than 19 free bytes: a run takes at most 5 bytes
        var blockSize = blockSize100k * BZip2Constants.BlockSizeUnit;
        _maxBlockLength = blockSize - 19;
        _block = new BZip2Block(blockSize);
    }

    /// <summary>Limits the number of threads to the ones whose tables fit in about half of the memory available to the process, but at least 1.</summary>
    private static int GetThreadCount(int maxDegreeOfParallelism, int blockSize100k)
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
            return 1;

        var threads = maxDegreeOfParallelism is -1 ? Environment.ProcessorCount : maxDegreeOfParallelism;
        if (threads <= 1)
            return 1;

        var maxThreads = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2 / (MemoryPerBlockSizeUnit * blockSize100k);
        return (int)Math.Clamp(maxThreads, 1, threads);
    }

    /// <summary>Gets the maximum number of threads that compress blocks, including the calling thread.</summary>
    public int MaxThreads => _maxThreads;

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _failure?.Throw();
        try
        {
            WriteCore(buffer);
        }
        catch (Exception ex)
        {
            // The output may contain a part of a block, and the encoder does not know which one: the stream cannot be finished
            _failure = ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    private void WriteCore(ReadOnlySpan<byte> buffer)
    {
        // A block holds consecutive bytes of the input, and the run in progress at the end of a call goes to the block in progress
        // (a block ends only after a run is added): the CRC of the block is computed on the input, which is faster than per run
        var hashed = 0;
        var runByte = _runByte;
        var runLength = _runLength;
        for (var i = 0; i < buffer.Length; i++)
        {
            var value = buffer[i];
            if (value == runByte && runLength < 255)
            {
                runLength++;
                continue;
            }

            if (runByte >= 0)
            {
                AddRun((byte)runByte, runLength);
                if (_block.Length >= _maxBlockLength)
                {
                    // The block ends with the run that ends before this byte
                    _blockCrc.Append(buffer[hashed..i]);
                    hashed = i;
                    EndBlock(isLast: false);
                }
            }

            runByte = value;
            runLength = 1;
        }

        _blockCrc.Append(buffer[hashed..]);
        _runByte = runByte;
        _runLength = runLength;
    }

    /// <summary>Writes the blocks that are full. The block in progress ends when it is full, or when the encoder is disposed.</summary>
    public override void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _failure?.Throw();
        try
        {
            WriteBlocks(waitForAll: true);
            _output.Flush();
        }
        catch (Exception ex)
        {
            _failure = ExceptionDispatchInfo.Capture(ex);
            throw;
        }
    }

    private void AddRun(byte value, int length)
    {
        var block = _block;
        var data = block.Data;
        if (length < 4)
        {
            data.AsSpan(block.Length, length).Fill(value);
            block.Length += length;
            return;
        }

        data.AsSpan(block.Length, 4).Fill(value);
        data[block.Length + 4] = (byte)(length - 4);
        block.Length += 5;
    }

    private void EndBlock(bool isLast)
    {
        var block = _block;
        if (block.Length is 0)
            return;

        block.Crc = _blockCrc.GetCurrentHashAsUInt32();
        _blockCrc.Reset();
        if (_maxThreads is 1 || (isLast && _pending.Count is 0))
        {
            // There is no other block to compress at the same time
            Compress(block);
            WriteBlock(block);
            block.Reset();
            return;
        }

        _pending.Enqueue(block);
        _block = _freeBlocks.TryPop(out var free) ? free : new BZip2Block(_blockSize100k * BZip2Constants.BlockSizeUnit);
        lock (_lock)
        {
            _waiting.Enqueue(block);

            // The calling thread fills the next blocks, then compresses blocks too when it must wait
            if (_activeWorkers < _maxThreads - 1)
            {
                _activeWorkers++;
                _workers.RemoveAll(static task => task.IsCompleted);
                _workers.Add(Task.Run(RunWorker));
            }
        }

        WriteBlocks(waitForAll: false);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "ReleaseBlocks disposes the blocks")]
    private void RunWorker()
    {
        while (true)
        {
            BZip2Block? block;
            lock (_lock)
            {
                if (!_waiting.TryDequeue(out block))
                {
                    _activeWorkers--;
                    return;
                }
            }

            Compress(block);
        }
    }

    private void Compress(BZip2Block block)
    {
        BZip2BlockEncoder? encoder;
        lock (_lock)
        {
            _encoders.TryPop(out encoder);
        }

        try
        {
            encoder ??= new BZip2BlockEncoder(_randomize, _passes);
            encoder.Encode(block);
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
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>
    /// Writes the first blocks that are compressed. When there are too many pending blocks, or when all of them must be written,
    /// the calling thread compresses the blocks that wait, then waits for the workers.
    /// </summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "ReleaseBlocks disposes the blocks")]
    private void WriteBlocks(bool waitForAll)
    {
        while (_pending.TryPeek(out var block))
        {
            BZip2Block? next = null;
            lock (_lock)
            {
                if (!block.IsCompleted)
                {
                    // A block per thread, and as many blocks that wait for a thread or for a previous block
                    if (!waitForAll && _pending.Count < _maxThreads * 2)
                        return;

                    if (!_waiting.TryDequeue(out next))
                    {
                        Monitor.Wait(_lock);
                        continue;
                    }
                }
            }

            if (next is not null)
            {
                Compress(next);
                continue;
            }

            _pending.Dequeue();
            _freeBlocks.Push(block);
            WriteBlock(block);
            block.Reset();
        }
    }

    private void WriteBlock(BZip2Block block)
    {
        block.Exception?.Throw();
        WriteHeader();
        foreach (var crc in block.OutputCrcs)
        {
            _streamCrc = BitOperations.RotateLeft(_streamCrc, 1) ^ crc;
        }

        _writer.Append(block.Output);
        _writer.WriteTo(_output);
    }

    private void WriteHeader()
    {
        if (_headerWritten)
            return;

        _headerWritten = true;
        _writer.Write(8, 'B');
        _writer.Write(8, 'Z');
        _writer.Write(8, 'h');
        _writer.Write(8, (uint)('0' + _blockSize100k));
    }

    private void Finish()
    {
        if (_runByte >= 0)
        {
            AddRun((byte)_runByte, _runLength);
            _runByte = -1;
        }

        EndBlock(isLast: true);
        WriteBlocks(waitForAll: true);
        WriteHeader();
        _writer.Write(24, (uint)(BZip2Constants.EndOfStreamMagic >> 24));
        _writer.Write(24, (uint)(BZip2Constants.EndOfStreamMagic & 0xFFFFFF));
        _writer.Write(32, _streamCrc);
        _writer.WriteFinalTo(_output);
        _output.Flush();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            try
            {
                // After a failure, the output misses data: the end of the stream would make it look valid
                if (_failure is null)
                {
                    Finish();
                }
            }
            finally
            {
                ReleaseBlocks();
                if (!_leaveOpen)
                {
                    _output.Dispose();
                }
            }
        }

        _disposed = true;
        base.Dispose(disposing);
    }

    private void ReleaseBlocks()
    {
        lock (_lock)
        {
            _waiting.Clear();
        }

        // The workers use the blocks
        Task.WaitAll(_workers);
        _block.Dispose();
        foreach (var block in _pending)
        {
            block.Dispose();
        }

        foreach (var block in _freeBlocks)
        {
            block.Dispose();
        }

        _writer.Release();
    }
}
