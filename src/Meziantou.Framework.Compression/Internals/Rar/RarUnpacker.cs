using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// The sliding window, the output and the filters shared by the RAR decoders. A decoder writes the decoded bytes in the
/// window (a power of two, indexed with a mask), at absolute positions that run over the files of a solid stream; the
/// bytes are written to the output once they are decoded and filtered. The window is allocated lazily: it grows with the
/// decoded data up to the dictionary size, bounded by <see cref="ArchiveReaderOptions.MaxMemoryUsage"/>. A dictionary that
/// does not fit in an array is made of a window for the last bytes, and of a <see cref="RarHistory"/> for the older ones.
/// <para>
/// A decoder can decode any number of files, one after the other: the ones of a solid stream, or independent ones, which
/// reuse the buffers.
/// </para>
/// </summary>
internal abstract class RarUnpacker
{
    /// <summary>The longest match of every RAR version, plus a margin: the decoders stop this far from the bytes not written yet.</summary>
    private protected const int MatchMargin = 0x1100;

    private const int MinWindowSize = 0x10000;

    // RAR allocates at least 256 KiB, whatever the dictionary size: the filters of a block may need it
    private const long MinMaxWindowSize = 0x40000;

    // The first window: the declared size of a file or of its dictionary does not say how much data the file really has
    private const long MaxInitialWindowSize = 4 * 1024 * 1024;
    private const int WindowGrowthFactor = 4;

    // The window and the segments of the history of a dictionary that does not fit in a window
    private const long LargeDictionaryWindowSize = 64 * 1024 * 1024;
    private const long HistorySegmentSize = 16 * 1024 * 1024;

    // How much is decoded ahead of the output, unless a filter needs a longer block
    private const long MaxDecodeAhead = 1024 * 1024;

    // A file of a solid stream is decoded to its end, so that the next one starts where the encoder started it, but not
    // further than this after its declared size
    private const long MaxExtraOutput = 4 * 1024 * 1024;

    private const int MaxPendingFilters = 8192;

    // Twice the largest block of a filter of RAR5
    private const int MaxFilterBufferSize = 0x800000;

    // RAR 2.9 applies several filters to the same block, such as DELTA then E8. There are 7 standard filters
    private const int MaxChainedFilters = 8;

    private readonly long _maxMemoryUsage;
    private readonly Queue<RarFilter> _filters = new();
    private long _dictionarySize;
    private long _maxWindowSize;
    private RarHistory? _history;
    private long _writtenPosition;
    private long _fileSize;
    private long _fileOutput;
    private long _lastFilterStart;
    private long _lastFilterEnd;
    private int _chainedFilters;
    private byte[]? _filterBuffer;
    private int _filterOutputOffset;
    private int _filterOutputEnd;
    private bool _started;

    protected RarUnpacker(long maxMemoryUsage)
    {
        _maxMemoryUsage = maxMemoryUsage;
    }

    /// <summary>Gets the array of the window. It may be longer than <see cref="WindowSize"/> when a previous file needed more.</summary>
    private protected byte[] Window { get; private set; } = [];

    private protected int WindowMask { get; private set; }

    private int WindowSize { get; set; }

    /// <summary>
    /// Gets or sets the size of the largest dictionary that is a single array (a power of two). The tests set a small
    /// value to decode small data with a <see cref="RarHistory"/>.
    /// </summary>
    internal long MaxContiguousDictionarySize { get; set; } = 1L << 30;

    /// <summary>Gets or sets the number of bytes decoded since the start of the solid stream.</summary>
    private protected long DecodedPosition { get; set; }

    /// <summary>Gets the position of the start of the current file in the solid stream.</summary>
    private protected long FileStart { get; private set; }

    /// <summary>Gets the declared size of the current file, or -1 when it is unknown.</summary>
    private protected long FileSize => _fileSize;

    /// <summary>Gets or sets a value indicating whether the compressed data of the current file ended.</summary>
    private protected bool FileEnded { get; set; }

    private protected RarBitReader Input { get; } = new();

    /// <summary>Gets the size of the buffers whose size depends on the data, which the decoder keeps for the next files.</summary>
    public virtual long MemoryUsage => Window.Length + (_filterBuffer?.Length ?? 0) + (_history?.MemoryUsage ?? 0);

    /// <summary>Gets a value indicating whether an error left the decoder in a state that cannot continue a solid stream.</summary>
    public bool IsBroken => _error is not null;

    private Exception? _error;

    /// <summary>Gets a value indicating whether the current file was decoded to its end (<see cref="FinishFile"/> succeeded).</summary>
    public bool IsFileFinished { get; private set; }

    /// <summary>
    /// Starts to decode a file. When <paramref name="solid"/> is <see langword="false"/>, the decoder starts from a new state,
    /// whatever the previous files (not decoded to their end, invalid, ...), and reuses its buffers.
    /// </summary>
    /// <param name="input">The compressed (and decrypted) data of the file.</param>
    /// <param name="size">The size of the file, or -1 when it is unknown.</param>
    /// <param name="dictionarySize">The dictionary size of the file.</param>
    /// <param name="solid">Whether the file continues the solid stream of the previous file.</param>
    /// <exception cref="InvalidDataException">The file needs a larger window than the maximum memory usage.</exception>
    public void StartFile(Stream input, long size, long dictionarySize, bool solid)
    {
        if (solid)
        {
            ThrowIfBroken();
        }

        IsFileFinished = false;
        if (!solid || !_started)
        {
            _error = null;
            WindowSize = 0;
            WindowMask = 0;
            DecodedPosition = 0;
            _dictionarySize = 0;
            _history = null;
            ResetState();
        }

        _started = true;
        _dictionarySize = Math.Max(_dictionarySize, Math.Max(MinMaxWindowSize, dictionarySize));
        Input.Reset(input);
        FileStart = DecodedPosition;
        _writtenPosition = DecodedPosition;
        _lastFilterStart = -1;
        _lastFilterEnd = DecodedPosition;
        _chainedFilters = 0;
        _filters.Clear();
        _filterOutputOffset = 0;
        _filterOutputEnd = 0;
        _fileSize = size;
        _fileOutput = 0;
        FileEnded = false;
        StartFileCore(solid);
        StartWindow();
    }

    /// <summary>Reads the decoded bytes of the current file.</summary>
    public int Read(Span<byte> buffer)
    {
        int read;
        while (!TryRead(buffer, out read))
        {
            Input.Fill();
        }

        return read;
    }

    /// <summary>Reads the decoded bytes of the current file, reading its compressed data asynchronously. A canceled read can be started again.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int read;
        while (!TryRead(buffer.Span, out read))
        {
            await Input.FillAsync(cancellationToken).ConfigureAwait(false);
        }

        return read;
    }

    /// <summary>Reads the decoded bytes of the current file, or returns <see langword="false"/> when the input must be filled first.</summary>
    private bool TryRead(Span<byte> buffer, out int read)
    {
        read = 0;
        if (buffer.IsEmpty)
            return true;

        ThrowIfBroken();
        if (_fileSize >= 0)
        {
            var remaining = _fileSize - _fileOutput;
            if (remaining <= 0)
                return true;

            if (buffer.Length > remaining)
            {
                buffer = buffer[..(int)remaining];
            }
        }

        try
        {
            while (true)
            {
                if (_filterOutputOffset < _filterOutputEnd)
                {
                    read = Math.Min(buffer.Length, _filterOutputEnd - _filterOutputOffset);
                    _filterBuffer.AsSpan(_filterOutputOffset, read).CopyTo(buffer);
                    _filterOutputOffset += read;
                    _fileOutput += read;
                    return true;
                }

                var readyEnd = DecodedPosition;
                if (_filters.TryPeek(out var filter))
                {
                    if (filter.Start == _writtenPosition)
                    {
                        if (DecodedPosition >= filter.Start + filter.Length)
                        {
                            RunFilters();
                            continue;
                        }

                        readyEnd = _writtenPosition;
                    }
                    else if (filter.Start < readyEnd)
                    {
                        readyEnd = filter.Start;
                    }
                }

                if (readyEnd > _writtenPosition)
                {
                    var index = (int)(_writtenPosition & WindowMask);
                    read = (int)Math.Min(Math.Min(readyEnd - _writtenPosition, buffer.Length), WindowSize - index);
                    Window.AsSpan(index, read).CopyTo(buffer);
                    _writtenPosition += read;
                    _fileOutput += read;
                    return true;
                }

                if (FileEnded)
                {
                    if (_filters.Count > 0)
                        throw new InvalidDataException("A filter of the compressed data extends after the end of the file.");

                    return true;
                }

                if (Input.NeedsInput)
                    return false;

                DecodeMore();
            }
        }
        catch (Exception ex)
        {
            _error = ex;
            throw;
        }
    }

    private void ThrowIfBroken()
    {
        if (_error is null)
            return;

        var message = "The data cannot be decoded after a previous error: " + _error.Message;
        throw _error switch
        {
            NotSupportedException => new NotSupportedException(message, _error),
            _ => new InvalidDataException(message, _error),
        };
    }

    /// <summary>
    /// Decodes the rest of the compressed data of the current file and discards it, so that the next file of the solid
    /// stream starts at the right position. An error marks the decoder as broken instead of throwing.
    /// </summary>
    public void FinishFile()
    {
        try
        {
            while (!TryFinishFile())
            {
                Input.Fill();
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            _error = ex;
        }
    }

    /// <summary>Does the same as <see cref="FinishFile"/>, reading the compressed data asynchronously. When it is canceled, it can be started again.</summary>
    public async ValueTask FinishFileAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!TryFinishFile())
            {
                await Input.FillAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            _error = ex;
        }
    }

    /// <summary>Finishes the file, or returns <see langword="false"/> when the input must be filled first.</summary>
    private bool TryFinishFile()
    {
        if (IsBroken || IsFileFinished)
            return true;

        var maxLength = (_fileSize < 0 ? _fileOutput : _fileSize) + MaxExtraOutput;
        while (!FileEnded)
        {
            if (Input.NeedsInput)
                return false;

            DiscardPending();
            DecodeMore();
            if (DecodedPosition - FileStart > maxLength)
                throw new InvalidDataException("The compressed data of the file are longer than its size.");
        }

        DiscardPending();
        IsFileFinished = true;
        return true;
    }

    private void DiscardPending()
    {
        _writtenPosition = DecodedPosition;
        _lastFilterStart = -1;
        _lastFilterEnd = Math.Max(_lastFilterEnd, DecodedPosition);
        _filters.Clear();
        _filterOutputOffset = 0;
        _filterOutputEnd = 0;
    }

    /// <summary>Resets the state of the decoder at the start of a solid stream.</summary>
    private protected abstract void ResetState();

    /// <summary>Prepares the decoding of a file (the window and the input are reset already).</summary>
    private protected abstract void StartFileCore(bool solid);

    /// <summary>
    /// Decodes symbols until <see cref="DecodedPosition"/> reaches <paramref name="limit"/>, or the compressed data of the
    /// file end (<see cref="FileEnded"/>). A symbol may write up to <see cref="MatchMargin"/> bytes past the limit. It stops
    /// before the limit when <see cref="RarBitReader.NeedsInput"/> is <see langword="true"/> before a symbol, or when
    /// <see cref="IsFilterQueueFull"/> is <see langword="true"/> after a filter.
    /// </summary>
    private protected abstract void Decode(long limit);

    /// <summary>Gets a value indicating whether the decoder must write its output before it queues another filter.</summary>
    private protected bool IsFilterQueueFull => _filters.Count >= MaxPendingFilters;

    /// <summary>Queues a filter of the output.</summary>
    private protected void AddFilter(RarFilter filter)
    {
        if (filter.Length <= 0)
            return;

        if (filter.Start < _lastFilterEnd)
        {
            // RAR 2.9 applies the filters of a block one after the other (the next one filters the output of the previous one)
            if (IsRar5 || _filters.Count is 0 || filter.Start != _lastFilterStart || filter.Start + filter.Length != _lastFilterEnd)
                throw new InvalidDataException("The filters of the compressed data overlap.");

            if (++_chainedFilters >= MaxChainedFilters)
                throw new InvalidDataException("The compressed data contain too many filters of the same block.");
        }
        else
        {
            _chainedFilters = 0;
        }

        // The output does not advance until the first filter has its whole block
        if (IsFilterQueueFull)
            throw new InvalidDataException("The compressed data contain too many filters.");

        if ((long)filter.Length * 2 > _maxMemoryUsage)
            throw new InvalidDataException("The filter of the compressed data needs more memory than the maximum memory usage.");

        _filters.Enqueue(filter);
        _lastFilterStart = filter.Start;
        _lastFilterEnd = filter.Start + filter.Length;
    }

    private void RunFilters()
    {
        var filter = _filters.Dequeue();
        var length = filter.Length;
        var required = length * 2;
        if (_filterBuffer is null || _filterBuffer.Length < required)
        {
            _filterBuffer = new byte[Math.Max(required, Math.Min((_filterBuffer?.Length ?? 0x8000) * 2, MaxFilterBufferSize))];
        }

        // Copy the block out of the window: the window keeps the unfiltered data the next matches refer to
        var index = (int)(filter.Start & WindowMask);
        var first = Math.Min(length, WindowSize - index);
        Window.AsSpan(index, first).CopyTo(_filterBuffer);
        Window.AsSpan(0, length - first).CopyTo(_filterBuffer.AsSpan(first));

        var offset = filter.Apply(_filterBuffer, filter.Start - FileStart, IsRar5);
        while (_filters.TryPeek(out var next) && next.Start == filter.Start && next.Length == length)
        {
            _filters.Dequeue();
            if (offset is not 0)
            {
                _filterBuffer.AsSpan(offset, length).CopyTo(_filterBuffer);
            }

            offset = next.Apply(_filterBuffer, filter.Start - FileStart, IsRar5);
        }

        _writtenPosition += length;
        _filterOutputOffset = offset;
        _filterOutputEnd = offset + length;
    }

    private protected virtual bool IsRar5 => false;

    private void DecodeMore()
    {
        long windowSize = WindowSize;
        var windowLimit = _writtenPosition + windowSize - MatchMargin;
        var limit = Math.Min(windowLimit, _writtenPosition + MaxDecodeAhead);
        if (_filters.TryPeek(out var filter) && filter.Start == _writtenPosition)
        {
            limit = Math.Max(limit, Math.Min(windowLimit, filter.Start + filter.Length));
        }

        if (windowSize < _maxWindowSize)
        {
            limit = Math.Min(limit, windowSize - MatchMargin);
        }

        if (_fileSize >= 0 && _fileSize < long.MaxValue - FileStart)
        {
            // Do not decode much more than the file needs: the output is read in chunks
            limit = Math.Min(limit, Math.Max(FileStart + _fileSize, DecodedPosition + 1));
        }

        if (DecodedPosition >= limit)
        {
            if (windowSize < _maxWindowSize && DecodedPosition + MatchMargin >= windowSize)
            {
                // The compressed data may have more bytes than the declared size of the file
                var newSize = GetWindowSize(windowSize * WindowGrowthFactor);
                GrowWindow(newSize > windowSize ? newSize : Math.Min(windowSize * WindowGrowthFactor, _maxWindowSize));
                return;
            }

            if (windowLimit <= DecodedPosition)
                throw new InvalidDataException("A filter block of the compressed data is larger than the dictionary.");

            limit = DecodedPosition + 1;
        }

        _history?.Append(Window, WindowSize, limit + MatchMargin - windowSize);
        Decode(limit);
    }

    /// <summary>Gets the position after which the current file does not write in the window.</summary>
    private long GetMaxPosition() => _fileSize < 0 || _fileSize >= long.MaxValue - FileStart - MatchMargin ? long.MaxValue : FileStart + _fileSize + MatchMargin;

    /// <summary>Gets the size of a window of at least <paramref name="minimum"/> bytes, or less when the file or the dictionary needs less.</summary>
    private long GetWindowSize(long minimum) => (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Clamp(Math.Min(minimum, GetMaxPosition()), MinWindowSize, _maxWindowSize));

    /// <summary>Checks the memory the dictionary of the current file needs, and creates its first window.</summary>
    private void StartWindow()
    {
        if (_dictionarySize <= MaxContiguousDictionarySize)
        {
            _maxWindowSize = (long)BitOperations.RoundUpToPowerOf2((ulong)_dictionarySize);
        }
        else
        {
            _maxWindowSize = Math.Max(WindowSize, Math.Min(MaxContiguousDictionarySize, LargeDictionaryWindowSize));
            var needed = Math.Min(_dictionarySize, GetMaxPosition());
            CheckMemoryUsage(needed);
            _history ??= new RarHistory((int)Math.Min(HistorySegmentSize, _maxWindowSize / 4), start: Math.Max(0, DecodedPosition - WindowSize));
            _history.SetCapacity(Math.Min(_dictionarySize, needed + MaxExtraOutput));
        }

        if (_fileSize >= 0)
        {
            // Fail now rather than after the bytes that fit in the memory
            CheckMemoryUsage(GetWindowSize(_maxWindowSize));
        }

        if (WindowSize is 0)
        {
            GrowWindow(GetWindowSize(_fileSize < 0 ? 0x100000 : MaxInitialWindowSize));
        }
    }

    private void CheckMemoryUsage(long size)
    {
        if (size > _maxMemoryUsage)
            throw new InvalidDataException($"The dictionary of the compressed data ({size} bytes) is larger than the maximum memory usage ({_maxMemoryUsage} bytes).");
    }

    private void GrowWindow(long size)
    {
        if (size <= WindowSize)
            return;

        CheckMemoryUsage(size);
        var mask = (int)(size - 1);
        var old = Window;

        // Until the positions wrap around the window, the bytes have the same index in a larger one
        if (old.Length < size || DecodedPosition > WindowSize)
        {
            var window = new byte[size];

            // Copy the last bytes of the old window to their positions in the new one
            var position = Math.Max(0, DecodedPosition - WindowSize);
            while (position < DecodedPosition)
            {
                var oldIndex = (int)(position & WindowMask);
                var newIndex = (int)(position & mask);
                var count = (int)Math.Min(Math.Min(DecodedPosition - position, WindowSize - oldIndex), window.Length - newIndex);
                old.AsSpan(oldIndex, count).CopyTo(window.AsSpan(newIndex));
                position += count;
            }

            Window = window;
        }

        WindowSize = (int)size;
        WindowMask = mask;
    }

    /// <summary>
    /// Copies a match. Throws when it refers to bytes before the start of the stream or of the dictionary, or when its
    /// distance is 0 (a repeated distance that no match set yet).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected void CopyMatch(byte[] window, int mask, long position, int length, ulong distance)
    {
        // A distance of 0 becomes the largest number
        if (distance - 1 >= (ulong)Math.Min(position, (long)mask + 1))
        {
            CopyDistantMatch(window, mask, position, length, distance);
            return;
        }

        CopyWindowMatch(window, mask, position, length, (int)distance);
    }

    private void CopyDistantMatch(byte[] window, int mask, long position, int length, ulong distance)
    {
        if (distance is 0)
            throw new InvalidDataException("The compressed data contain a match whose distance is 0.");

        if (_history is null || distance > (ulong)position || distance > (ulong)_dictionarySize || position - (long)distance < _history.Start)
            throw new InvalidDataException("The compressed data refer to data before the start of the dictionary.");

        // The source is out of the window, so it does not overlap the destination
        var source = position - (long)distance;
        var destination = (int)(position & mask);
        var first = Math.Min(length, mask + 1 - destination);
        _history.CopyTo(source, window.AsSpan(destination, first));
        _history.CopyTo(source + first, window.AsSpan(0, length - first));
    }

    /// <summary>Copies a match whose distance is at most the decoded size and the window size.</summary>
    private static void CopyWindowMatch(byte[] window, int mask, long position, int length, int distance)
    {
        var destination = (int)(position & mask);
        var source = (destination - distance) & mask;
        if (destination + length <= mask + 1 && source + length <= mask + 1)
        {
            if (distance >= length)
            {
                window.AsSpan(source, length).CopyTo(window.AsSpan(destination));
            }
            else if (distance == 1)
            {
                window.AsSpan(destination, length).Fill(window[source]);
            }
            else
            {
                // The bytes between the source and the destination repeat: copy them in chunks that double
                var copied = 0;
                var step = distance;
                while (copied < length)
                {
                    var count = Math.Min(step, length - copied);
                    window.AsSpan(source, count).CopyTo(window.AsSpan(destination + copied));
                    copied += count;
                    step += count;
                }
            }

            return;
        }

        for (var i = 0; i < length; i++)
        {
            window[destination] = window[source];
            destination = (destination + 1) & mask;
            source = (source + 1) & mask;
        }
    }
}
