// The XZ container, after the XZ file format specification and xz-utils (liblzma), which is in the public domain.
using System.Runtime.ExceptionServices;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Decodes XZ data: concatenated streams with stream padding, blocks with a chain of filters (LZMA2, delta and the BCJ
/// filters), the checks of the blocks, and the index, which must describe the blocks.
/// </summary>
/// <remarks>
/// With several threads, the blocks whose header declares their sizes are read whole, decompressed on the thread pool, and
/// returned in order. The other blocks are decompressed by the calling thread, after the previous ones are returned.
/// </remarks>
internal sealed class XzReader : ReadOnlyStreamBase
{
    private readonly LzmaInputBuffer _input;
    private readonly long _maxMemoryUsage;
    private readonly bool _throwOnUnsupportedCheck;
    private readonly XzBlockSummary _blocks = new();
    private readonly XzBlockSummary _records = new();
    private State _state = State.StreamHeader;
    private long _streamPadding;
    private XzFormat.Check? _check;
    private int _checkType;
    private XzBlockHeader? _blockHeader;
    private XzBlockDecoder? _block;
    private XzIndexReader? _index;
    private bool _disposed;

    // The blocks that are decompressed on the thread pool, in order
    private readonly int _maxJobs;
    private readonly Queue<XzBlockJob> _jobs = new();
    private readonly Stack<XzBlockJob> _freeJobs = new();
    private readonly CancellationTokenSource? _jobsCancellation;
    private XzBlockJob? _collectedJob;
    private bool _waitForJob;
    private ExceptionDispatchInfo? _inputFailure;

    /// <param name="input">The XZ data. The caller owns the buffer.</param>
    /// <param name="maxMemoryUsage">The number of bytes the decoders may allocate for their windows and for the blocks they keep in memory.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of blocks to decompress at the same time.</param>
    /// <param name="throwOnUnsupportedCheck">Whether to throw when the integrity check of a stream cannot be verified.</param>
    public XzReader(LzmaInputBuffer input, long maxMemoryUsage, int maxDegreeOfParallelism, bool throwOnUnsupportedCheck)
    {
        _input = input;
        _maxMemoryUsage = maxMemoryUsage;
        _throwOnUnsupportedCheck = throwOnUnsupportedCheck;
        _maxJobs = maxDegreeOfParallelism;
        if (_maxJobs > 1)
        {
            _jobsCancellation = new CancellationTokenSource();
        }
    }

    private enum State
    {
        StreamHeader,
        StreamPadding,
        BlockHeaderOrIndex,
        BlockStart,
        CollectBlock,
        BlockData,
        BlockTrailer,
        IndexRecords,
        IndexEnd,
        End,
    }

    /// <summary>What the decoder needs before it can continue.</summary>
    private enum Need
    {
        /// <summary>Nothing: the read is complete.</summary>
        None,

        /// <summary>The bytes that were requested from the input.</summary>
        Input,

        /// <summary>A read of the data of the current block.</summary>
        BlockData,

        /// <summary>The completion of the first job.</summary>
        Job,
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        while (true)
        {
            switch (Decode(buffer, out var read))
            {
                case Need.None:
                    return read;

                case Need.Input:
                    _input.Fill();
                    break;

                case Need.BlockData:
                    read = _block!.Data.Read(buffer);
                    if (EndBlockRead(buffer[..read]))
                        return read;

                    break;

                default:
                    _jobs.Peek().Completion.Wait(CancellationToken.None);
                    break;
            }
        }
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        while (true)
        {
            // The input may contain any number of empty blocks and streams
            cancellationToken.ThrowIfCancellationRequested();
            switch (Decode(buffer.Span, out var read))
            {
                case Need.None:
                    return read;

                case Need.Input:
                    await _input.FillAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case Need.BlockData:
                    read = await _block!.Data.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (EndBlockRead(buffer.Span[..read]))
                        return read;

                    break;

                default:
                    await _jobs.Peek().Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>Adds the data that was read from the current block to its check.</summary>
    /// <returns><see langword="false"/> at the end of the block.</returns>
    private bool EndBlockRead(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            _state = State.BlockTrailer;
            return false;
        }

        _block!.Append(data);
        return true;
    }

    /// <summary>Decodes the next bytes, or returns what is needed first. The state does not change until the need is met.</summary>
    private Need Decode(Span<byte> buffer, out int read)
    {
        while (true)
        {
            if (_jobs.TryPeek(out var job) && (_waitForJob || job.IsCompleted))
            {
                read = 0;
                if (!job.IsCompleted)
                    return Need.Job;

                read = job.Read(buffer);
                if (read > 0)
                    return Need.None;

                _freeJobs.Push(_jobs.Dequeue());

                // The other jobs are returned before the failure of the input that follows them
                _waitForJob = _inputFailure is not null;
                continue;
            }

            _inputFailure?.Throw();
            try
            {
                if (DecodeInput(out var need))
                {
                    read = 0;
                    return need;
                }
            }
            catch (Exception ex) when (_jobs.Count > 0 && IsPermanentFailure(ex))
            {
                _inputFailure = ExceptionDispatchInfo.Capture(ex);
                _waitForJob = true;
            }
        }
    }

    /// <summary>Reads the next part of the input.</summary>
    /// <returns><see langword="true"/> when the decoder needs <paramref name="need"/> to continue.</returns>
    private bool DecodeInput(out Need need)
    {
        need = Need.Input;
        switch (_state)
        {
            case State.StreamHeader:
                if (!_input.IsBuffered(XzFormat.StreamHeaderSize))
                    return true;

                ReadStreamHeader();
                _state = State.BlockHeaderOrIndex;
                return false;

            case State.StreamPadding:
                SkipStreamPadding();
                return _state is State.StreamPadding;

            case State.BlockHeaderOrIndex:
                return !TryReadBlockHeaderOrIndex();

            case State.BlockStart:
                StartBlock();
                return false;

            case State.CollectBlock:
                if (!_input.IsBuffered(1))
                    return true;

                if (_collectedJob!.Collect(_input) || _input.IsEndOfStream)
                {
                    _collectedJob.Start(_jobsCancellation!.Token);
                    _jobs.Enqueue(_collectedJob);
                    _collectedJob = null;
                    _blocks.Add((ulong)(_blockHeader!.Size + _blockHeader.CompressedSize + _check!.Size), (ulong)_blockHeader.UncompressedSize);
                    _state = State.BlockHeaderOrIndex;
                }

                return false;

            case State.BlockData:
                need = Need.BlockData;
                return true;

            case State.BlockTrailer:
                if (!_input.IsBuffered(_block!.TrailerSize))
                    return true;

                _block.ReadTrailer();
                _blocks.Add((ulong)_block.UnpaddedSize, (ulong)_block.UncompressedSize);
                _block.Dispose();
                _block = null;
                _state = State.BlockHeaderOrIndex;
                return false;

            case State.IndexRecords:
                return !TryReadIndexRecords();

            case State.IndexEnd:
                if (!_index!.TryReadEnd(_checkType))
                    return true;

                _index = null;
                _streamPadding = 0;
                _state = State.StreamPadding;
                return false;

            default:
                need = Need.None;
                return true;
        }
    }

    private void ReadStreamHeader()
    {
        var checkType = XzFormat.ParseStreamHeader(_input.ReadExactly(XzFormat.StreamHeaderSize));
        if (_check is null || checkType != _checkType)
        {
            _check?.Dispose();
            _check = new XzFormat.Check(checkType);
            _checkType = checkType;
        }

        if (_throwOnUnsupportedCheck && !_check.IsSupported)
            throw XzFormat.UnsupportedCheck(checkType);

        _blocks.Reset();
        _records.Reset();
    }

    /// <summary>Skips the stream padding up to the next stream or to the end of the data. The state does not change when the input must be filled.</summary>
    private void SkipStreamPadding()
    {
        var padding = _input.AvailableSpan.IndexOfAnyExcept((byte)0);
        var count = padding < 0 ? _input.Available : padding;
        _streamPadding += count;
        _input.Position += count;
        if (padding < 0 && !_input.IsBuffered(1))
            return;

        if (_streamPadding % 4 != 0)
            throw new InvalidDataException("The XZ data is corrupt: the stream padding is not a multiple of 4 bytes.");

        _state = padding < 0 ? State.End : State.StreamHeader;
    }

    private bool TryReadBlockHeaderOrIndex()
    {
        if (!_input.IsBuffered(1))
            return false;

        var first = _input.Available > 0 ? _input.AvailableSpan[0] : throw new InvalidDataException("Unexpected end of data.");
        if (first == 0)
        {
            // The data of the blocks is returned without waiting for what follows them
            if (_jobs.Count > 0)
            {
                _waitForJob = true;
                return true;
            }

            _index ??= new XzIndexReader(_input);
            if (!_index.TryReadCount())
                return false;

            if (_index.RemainingRecords != _blocks.Count)
                throw new InvalidDataException("The XZ data is corrupt: the index does not have a record per block.");

            _state = State.IndexRecords;
            return true;
        }

        var size = XzBlockHeader.GetSize(first);
        if (!_input.IsBuffered(size))
            return false;

        _blockHeader = XzBlockHeader.Parse(_input.ReadExactly(size));
        _state = State.BlockStart;
        return true;
    }

    /// <summary>Starts to collect the block for a job, or to decode it. The state does not change when a job must complete first.</summary>
    private void StartBlock()
    {
        var header = _blockHeader!;
        var memoryUsage = _maxJobs > 1 ? XzBlockJob.GetMemoryUsage(header, _check!.Size) : -1;
        if (memoryUsage >= 0 && memoryUsage <= _maxMemoryUsage)
        {
            if (_jobs.Count >= _maxJobs)
            {
                _waitForJob = true;
                return;
            }

            // The buffers of the completed jobs are used again, unless they and the new ones exceed the limit
            _freeJobs.TryPop(out var job);
            if (GetJobsMemoryUsage() + (job?.MemoryUsage ?? 0) + memoryUsage > _maxMemoryUsage)
            {
                job = null;
                _freeJobs.Clear();
                if (GetJobsMemoryUsage() + memoryUsage > _maxMemoryUsage)
                {
                    _waitForJob = true;
                    return;
                }
            }

            _collectedJob = job ?? new XzBlockJob();
            _collectedJob.Initialize(header, _checkType, _check!.Size);
            _state = State.CollectBlock;
            return;
        }

        if (_jobs.Count > 0)
        {
            _waitForJob = true;
            return;
        }

        _freeJobs.Clear();
        _block = new XzBlockDecoder(header, _input, _check!, _maxMemoryUsage);
        _state = State.BlockData;
    }

    private long GetJobsMemoryUsage()
    {
        long result = 0;
        foreach (var job in _jobs)
        {
            result += job.MemoryUsage;
        }

        foreach (var job in _freeJobs)
        {
            result += job.MemoryUsage;
        }

        return result;
    }

    private bool TryReadIndexRecords()
    {
        while (_index!.RemainingRecords > 0)
        {
            if (!_index.TryReadRecord(out var unpaddedSize, out var uncompressedSize))
                return false;

            _records.Add(unpaddedSize, uncompressedSize);
        }

        if (!_records.IsSameAs(_blocks))
            throw new InvalidDataException("The XZ data is corrupt: the index does not match the blocks.");

        _state = State.IndexEnd;
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _block?.Dispose();
            _check?.Dispose();

            // The jobs only use their own buffers: they stop without anything to wait for
            _jobsCancellation?.Cancel();
            _jobsCancellation?.Dispose();
        }

        base.Dispose(disposing);
    }
}
