using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Finds the matches of every position of an input on another thread, ahead of the encoder, in batches of matches. As the match
/// finder updates its tables the same way whether the encoder uses the matches of a position or not, the encoder gets the
/// matches it would find itself.
/// </summary>
/// <remarks>
/// The thread has its own copy of the window, so that moving the data of one window does not need to wait for the other thread.
/// Only a binary tree is worth it: the hash chains are much faster to update than to search.
/// </remarks>
[SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "Lzma2BlockCompressor does not use threads on the browser")]
internal sealed class LzmaMatchFinderThread : IDisposable
{
    // The memory of the batches: 64 batches of 64 KiB
    private const int BatchCount = 64;
    private const int BatchLength = 1 << 14;

    /// <summary>The number of bytes of the batches.</summary>
    public const long BatchesMemoryUsage = (long)BatchCount * BatchLength * sizeof(uint);

    /// <summary>The largest number of values of a position: the number of values, then the pairs (length, distance - 1).</summary>
    private const int MaxValuesPerPosition = 1 + (LzmaConstants.MatchLenMax * 2) + 2 + 1;

    private readonly LzmaEncoderSettings _settings;
    private readonly uint[][] _batches = new uint[BatchCount][];
    private readonly int[] _batchLengths = new int[BatchCount];
    private readonly SemaphoreSlim _filled = new(0);
    private readonly SemaphoreSlim _free = new(0);
    private LzmaMatchFinder? _matchFinder;
    private Task? _task;
    private volatile bool _stopping;
    private ExceptionDispatchInfo? _exception;

    // The state of the encoder thread
    private uint[] _current = [];
    private int _currentPosition;
    private int _currentLength;
    private int _nextBatch;

    public LzmaMatchFinderThread(LzmaEncoderSettings settings)
    {
        _settings = settings;
        for (var i = 0; i < _batches.Length; i++)
        {
            _batches[i] = new uint[BatchLength];
        }
    }

    /// <summary>Gets a value indicating whether the thread finds the matches of an input: between <see cref="Start"/> and <see cref="Stop"/>.</summary>
    public bool IsRunning => _task is not null;

    /// <summary>Starts to find the matches of an input, which must not change until <see cref="Stop"/>.</summary>
    public void Start(SegmentedBuffer input, int dictionarySize)
    {
        while (_filled.Wait(0))
        {
        }

        while (_free.Wait(0))
        {
        }

        _free.Release(BatchCount);
        _stopping = false;
        _exception = null;
        _current = [];
        _currentPosition = 0;
        _currentLength = 0;
        _nextBatch = 0;

        // A dedicated thread: the encoder would wait for a thread of the pool that may not be available
        _task = Task.Factory.StartNew(() => Run(input, dictionarySize), CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
    }

    /// <summary>Stops the thread, before or after the end of its input.</summary>
    public void Stop()
    {
        if (_task is null)
            return;

        _stopping = true;
        _free.Release();
        _task.GetAwaiter().GetResult();
        _task = null;
    }

    /// <summary>Gets the matches of the next position, as <see cref="LzmaMatchFinder.GetMatches"/>.</summary>
    public int GetMatches(uint[] distances)
    {
        if (_currentPosition == _currentLength)
        {
            MoveToNextBatch();
        }

        var count = (int)_current[_currentPosition];
        _current.AsSpan(_currentPosition + 1, count).CopyTo(distances);
        _currentPosition += 1 + count;
        return count;
    }

    /// <summary>Ignores the matches of the next positions.</summary>
    public void Skip(uint count)
    {
        for (; count != 0; count--)
        {
            if (_currentPosition == _currentLength)
            {
                MoveToNextBatch();
            }

            _currentPosition += 1 + (int)_current[_currentPosition];
        }
    }

    private void MoveToNextBatch()
    {
        if (_currentLength != 0)
        {
            _free.Release();
        }

        _filled.Wait();
        _exception?.Throw();
        _current = _batches[_nextBatch];
        _currentLength = _batchLengths[_nextBatch];
        _currentPosition = 0;
        _nextBatch = (_nextBatch + 1) % BatchCount;
    }

    private void Run(SegmentedBuffer input, int dictionarySize)
    {
        try
        {
            if (_matchFinder?.TryReset(dictionarySize, producer: null, input.Length) is not true)
            {
                _matchFinder?.Dispose();
                _matchFinder = null;
                _matchFinder = LzmaMatchFinder.Create(_settings, dictionarySize, keepBefore: 0, maxInputLength: input.Length);
            }

            FindMatches(_matchFinder, input);
        }
        catch (Exception ex)
        {
            // The encoder throws it when it needs the next batch
            _exception = ExceptionDispatchInfo.Capture(ex);
            _filled.Release();
        }
    }

    private void FindMatches(LzmaMatchFinder matchFinder, SegmentedBuffer input)
    {
        var batchIndex = -1;
        uint[] batch = [];
        var length = 0;
        var segmentIndex = 0;
        ReadOnlySpan<byte> segment = default;
        while (true)
        {
            // Fill the window
            while (true)
            {
                if (segment.IsEmpty)
                {
                    if (segmentIndex == input.SegmentCount)
                        break;

                    segment = input.GetSegment(segmentIndex++);
                }

                var appended = matchFinder.Append(segment);
                segment = segment[appended..];
                if (!segment.IsEmpty)
                    break;
            }

            var isEnd = segment.IsEmpty && segmentIndex == input.SegmentCount;
            if (isEnd)
            {
                matchFinder.EndInput();
            }

            var count = isEnd ? matchFinder.Available : matchFinder.Available - LzmaConstants.MatchLenMax;
            while (count > 0)
            {
                if (batch.Length - length < MaxValuesPerPosition)
                {
                    if (batchIndex >= 0)
                    {
                        _batchLengths[batchIndex] = length;
                        _filled.Release();
                    }

                    _free.Wait();
                    if (_stopping)
                        return;

                    batchIndex = (batchIndex + 1) % BatchCount;
                    batch = _batches[batchIndex];
                    length = 0;
                }

                count -= matchFinder.FindMatches(count, batch, ref length, MaxValuesPerPosition);
            }

            if (isEnd)
            {
                if (length > 0)
                {
                    _batchLengths[batchIndex] = length;
                    _filled.Release();
                }

                return;
            }
        }
    }

    public void Dispose()
    {
        Stop();
        _matchFinder?.Dispose();
        _matchFinder = null;
        _filled.Dispose();
        _free.Dispose();
    }
}
