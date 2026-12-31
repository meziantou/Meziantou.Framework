using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the groups of a VarDCT frame that is only shown, and filters, converts and stores its rows as soon as the groups
/// that they depend on are decoded. Only a few rows of groups are kept (<see cref="JpegXlRowPlanes"/>), instead of
/// the samples of the whole frame, which are larger than the caches of the processor.
/// </summary>
/// <remarks>
/// <para>
/// The band of rows of a row of groups ends above its last rows, by the reach of the filters: it reads the row of groups and the end of
/// the one above it, never the one below. A row of groups is replaced once its band and the next one are stored.
/// </para>
/// <para>
/// Several workers take the parts of the bands that are ready first, then the groups in their order. The samples do not
/// depend on the number of workers, and the error is the one of the first group that fails: the groups before it are
/// already taken, and are decoded.
/// </para>
/// </remarks>
internal sealed class JpegXlRowDecoder : IDisposable
{
    // The rows of a part of a band when several workers filter it: the filters compute again a few rows around each part
    private const int RowsPerPart = 32;

    // Two rows of groups are the fewest that a band reads
    private const int MinSlots = 2;
    private const int MinGroupColumns = 2;

    // The image is allocated while the memory of a group is still in use, which is not the case when the whole frame is
    // decoded first: the samples that are not kept (12 bytes per pixel) must be larger than this memory (0.8 MB)
    private const long MinSavedPixels = 2L * JpegXlRowPlanes.RowsPerGroup * JpegXlRowPlanes.RowsPerGroup;

    // The error of a band is reported when no group fails
    private const int BandFailure = int.MaxValue - 1;

    /// <summary>Decodes the passes of a group and computes its samples.</summary>
    public delegate void GroupDecoder(JpegXlBitReader reader, JpegXlVarDctDecoder varDct, int group);

    private readonly JpegXlVarDctDecoder.RowFilter _filter;
    private readonly GroupDecoder _decodeGroup;
    private readonly IJpegXlRowOutput _output;
    private readonly CancellationToken _cancellationToken;
    private readonly JpegXlRowPlanes _planes;
    private readonly List<Worker> _workers = [];
    private readonly int _height;
    private readonly int _groupColumns;
    private readonly int _groupRows;

    // The state below is read and written under the lock
    private readonly object _lock = new();
    private readonly Queue<(int Band, int Start, int End)> _parts = new();
    private readonly int[] _remainingGroups;
    private readonly int[] _remainingParts;
    private int _nextGroup;
    private int _storedBands;
    private int _activeWorkers;
    private bool _isClosed;
    private int _failedItem = int.MaxValue;
    private Exception? _failure;

    private JpegXlRowDecoder(JpegXlFrameHeader frame, JpegXlVarDctDecoder varDct, int maxDegreeOfParallelism, GroupDecoder decodeGroup, IJpegXlRowOutput output, AllocationScope scope, CancellationToken cancellationToken)
    {
        _decodeGroup = decodeGroup;
        _output = output;
        _cancellationToken = cancellationToken;
        _height = (int)frame.CodedHeight;
        _groupColumns = (int)frame.GroupColumns;
        _groupRows = (int)frame.GroupRows;
        _remainingGroups = new int[_groupRows];
        _remainingGroups.AsSpan().Fill(_groupColumns);
        _remainingParts = new int[_groupRows];
        _remainingParts.AsSpan().Fill(int.MaxValue);

        try
        {
            _filter = varDct.CreateRowFilter();

            // The groups that the workers decode at the same time, one row more since they are not aligned, and the one above
            var workers = JpegXlGroupWorkers.GetWorkerCount(maxDegreeOfParallelism, (int)frame.GroupCount, (long)frame.Width * frame.Height);
            JpegXlRowPlanes? planes = null;
            if (workers > 1)
            {
                try
                {
                    planes = new JpegXlRowPlanes(varDct.GetPlaneWidth(0), Math.Min(_groupRows, ((workers + _groupColumns - 1) / _groupColumns) + MinSlots), scope);
                    AddWorker(planes);
                }
                catch (ImageResourceLimitException)
                {
                    // The memory that the other workers add does not fail a file that one worker decodes
                    planes?.Dispose();
                    planes = null;
                    workers = 1;
                }
            }

            if (planes is null)
            {
                _planes = new JpegXlRowPlanes(varDct.GetPlaneWidth(0), MinSlots, scope);
                AddWorker(_planes);
            }
            else
            {
                _planes = planes;
            }

            if (workers > 1)
            {
                varDct.PrepareGroups();
                try
                {
                    while (_workers.Count < workers)
                    {
                        AddWorker(_planes);
                    }
                }
                catch (ImageResourceLimitException)
                {
                    // The workers that exceed the live-allocation limit are not needed
                }
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        void AddWorker(JpegXlRowPlanes planes) => _workers.Add(new Worker(varDct.CreateRowWorker(planes), _filter, (int)frame.CodedWidth, output.ScratchLength, scope));
    }

    /// <summary>Determines whether the rows of a frame of this size can be decoded this way, in less memory than its whole samples.</summary>
    public static bool IsSupported(JpegXlFrameHeader frame)
        => !frame.IsModular && frame.GroupColumns >= MinGroupColumns && ((long)frame.CodedHeight - (MinSlots * JpegXlRowPlanes.RowsPerGroup)) * frame.CodedWidth >= MinSavedPixels;

    /// <summary>Decodes the groups of a frame and writes its rows.</summary>
    /// <param name="frame">The frame header (<see cref="IsSupported"/>); its channels are not subsampled.</param>
    /// <param name="varDct">The decoder, once <c>HfGlobal</c> is read.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of workers.</param>
    /// <param name="decodeGroup">Decodes a group with the reader and the decoder of a worker.</param>
    /// <param name="output">Receives the rows.</param>
    /// <param name="scope">The scope of the working memory.</param>
    /// <param name="cancellationToken">The token checked between rows and groups.</param>
    public static void Decode(JpegXlFrameHeader frame, JpegXlVarDctDecoder varDct, int maxDegreeOfParallelism, GroupDecoder decodeGroup, IJpegXlRowOutput output, AllocationScope scope, CancellationToken cancellationToken)
    {
        using var decoder = new JpegXlRowDecoder(frame, varDct, maxDegreeOfParallelism, decodeGroup, output, scope, cancellationToken);
        decoder.Run();
    }

    public void Dispose()
    {
        foreach (var worker in _workers)
        {
            worker.Dispose();
        }

        _workers.Clear();
        _planes?.Dispose();
        _filter?.Dispose();
    }

    private void Run()
    {
        for (var i = _workers.Count - 1; i > 0; i--)
        {
            ThreadPool.QueueUserWorkItem(static state => state.Decoder.RunPoolWorker(state.Worker), (Decoder: this, Worker: _workers[i]), preferLocal: false);
        }

        RunItems(_workers[0]);

        // A worker that the thread pool starts later finds the decoder closed: it does not touch the memory, which is returned
        lock (_lock)
        {
            _isClosed = true;
            while (_activeWorkers > 0)
            {
                Wait();
            }
        }

        if (_failure is not null)
        {
            ExceptionDispatchInfo.Throw(_failure);
        }
    }

    private void RunPoolWorker(Worker worker)
    {
        lock (_lock)
        {
            if (_isClosed)
                return;

            _activeWorkers++;
        }

        RunItems(worker);
        lock (_lock)
        {
            _activeWorkers--;
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>Decodes groups and stores parts of bands until none is left.</summary>
    private void RunItems(Worker worker)
    {
        while (TryTake(out var group, out var part))
        {
            try
            {
                if (group >= 0)
                {
                    _decodeGroup(worker.Reader, worker.VarDct, group);
                }
                else
                {
                    _filter.Apply(_planes, part.Start, part.End, worker.FilterMemory, worker.Rows, (y, first, second, third) => _output.WriteRow(y, first, second, third, worker.Scratch), _cancellationToken);
                }
            }
            catch (Exception exception)
            {
                Fail(group >= 0 ? group : BandFailure, exception);
                continue;
            }

            if (group >= 0)
            {
                CompleteGroup(group / _groupColumns);
            }
            else
            {
                CompletePart(part.Band);
            }
        }
    }

    private bool TryTake(out int group, out (int Band, int Start, int End) part)
    {
        lock (_lock)
        {
            while (true)
            {
                group = -1;
                if (_failure is not null)
                {
                    part = default;
                    return false;
                }

                if (_parts.TryDequeue(out part))
                    return true;

                // The row of groups that the next group replaces is read by its band and by the next one
                if (_nextGroup < _groupColumns * _groupRows && (_nextGroup / _groupColumns) - _planes.SlotCount <= Math.Max(-1, _storedBands - MinSlots))
                {
                    group = _nextGroup++;
                    return true;
                }

                if (_storedBands == _groupRows)
                    return false;

                // The groups and the parts that are left depend on the ones of other workers
                Wait();
            }
        }
    }

    private void CompleteGroup(int row)
    {
        lock (_lock)
        {
            if (--_remainingGroups[row] != 0)
                return;

            // A band reads its row of groups and the one above
            var isReady = row == 0 || _remainingGroups[row - 1] == 0;
            var isNextReady = row + 1 < _groupRows && _remainingGroups[row + 1] == 0;
            if (isReady)
            {
                AddBand(row);
            }

            if (isNextReady)
            {
                AddBand(row + 1);
            }

            if (isReady || isNextReady)
            {
                Monitor.PulseAll(_lock);
            }
        }
    }

    /// <summary>Adds the parts of a band whose samples are decoded, under the lock.</summary>
    private void AddBand(int row)
    {
        var start = row == 0 ? 0 : (row * JpegXlRowPlanes.RowsPerGroup) - _filter.Reach;
        var end = row == _groupRows - 1 ? _height : ((row + 1) * JpegXlRowPlanes.RowsPerGroup) - _filter.Reach;
        var count = _workers.Count == 1 ? 1 : Math.Max(1, (end - start) / RowsPerPart);
        _remainingParts[row] = count;
        for (var i = 0; i < count; i++)
        {
            _parts.Enqueue((row, start + RowBands.GetBandStart(end - start, i, count), start + RowBands.GetBandStart(end - start, i + 1, count)));
        }
    }

    private void CompletePart(int band)
    {
        lock (_lock)
        {
            if (--_remainingParts[band] != 0)
                return;

            // The number of bands that are stored from the top of the frame
            while (_storedBands < _groupRows && _remainingParts[_storedBands] == 0)
            {
                _storedBands++;
            }

            Monitor.PulseAll(_lock);
        }
    }

    private void Fail(int item, Exception exception)
    {
        lock (_lock)
        {
            if (item < _failedItem)
            {
                _failedItem = item;
                _failure = exception;
            }

            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>Waits, under the lock, for another worker to complete an item: a single worker never waits.</summary>
    private void Wait()
    {
        if (OperatingSystem.IsBrowser())
            throw new InvalidOperationException("The rows of the frame are not decoded in order.");

        Monitor.Wait(_lock);
    }

    /// <summary>The memory of a worker: its reader, its group, the rings of the filters, the filtered row and the converted one.</summary>
    private sealed class Worker : IDisposable
    {
        private Av1PooledArray<float>? _filterMemory;
        private Av1PooledArray<float>? _rows;
        private Av1PooledArray<byte>? _scratch;

        public Worker(JpegXlVarDctDecoder varDct, JpegXlVarDctDecoder.RowFilter filter, int width, int scratchLength, AllocationScope scope)
        {
            VarDct = varDct;
            try
            {
                _filterMemory = Av1PooledArray<float>.Rent(scope, filter.MemoryLength, clear: false);
                _rows = Av1PooledArray<float>.Rent(scope, 3L * width, clear: false);
                _scratch = Av1PooledArray<byte>.Rent(scope, scratchLength, clear: false);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public JpegXlBitReader Reader { get; } = new();

        public JpegXlVarDctDecoder VarDct { get; }

        public Span<float> FilterMemory => _filterMemory!.Span;

        public Span<float> Rows => _rows!.Span;

        public Span<byte> Scratch => _scratch!.Span;

        public void Dispose()
        {
            VarDct.Dispose();
            _filterMemory?.Dispose();
            _filterMemory = null;
            _rows?.Dispose();
            _rows = null;
            _scratch?.Dispose();
            _scratch = null;
        }
    }
}
