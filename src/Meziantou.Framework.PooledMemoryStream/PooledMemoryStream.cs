using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>
/// A <see cref="MemoryStream"/> whose storage is a chain of pooled byte arrays rented from a process-wide pool shared
/// by all instances. The stream also implements <see cref="IBufferWriter{T}"/> (explicit implementation), so it can be
/// used as a destination for APIs such as <c>Utf8JsonWriter</c>.
/// </summary>
/// <remarks>
/// <para>
/// Unlike <see cref="MemoryStream"/>, growing the stream never reallocates and copies a single backing array: new
/// pooled blocks are appended to a chain. Blocks are only ever rented in the discrete sizes configured by
/// <see cref="PooledMemoryStreamOptions"/>, which keeps the shared pool buckets small and reusable.
/// </para>
/// <para>
/// Buffers (including the array returned by <see cref="GetBuffer"/> / <see cref="TryGetBuffer"/>, and the spans
/// returned by the <see cref="IBufferWriter{T}"/> members) are owned by the stream and can be returned to the pool when
/// the stream is disposed. Accessing them after the stream is disposed is undefined behavior.
/// </para>
/// <para>
/// An array returned by <see cref="GetBuffer"/> / <see cref="TryGetBuffer"/> is never returned to the pool before the
/// stream is disposed, so no other stream can rent it while the caller may still hold it. As with
/// <see cref="MemoryStream"/>, it stays the stream's storage (shrinking the stream with <see cref="SetLength"/> or
/// <see cref="Capacity"/> keeps it, so later writes overwrite it) until a later <see cref="GetBuffer"/> /
/// <see cref="TryGetBuffer"/> call has to consolidate several blocks into a new array; from then on it remains valid
/// but no longer reflects the contents of the stream. The stream does not reference the replaced array any more and never
/// returns it to the pool: the garbage collector reclaims it when the caller drops it. The new array is at least twice as
/// large as the one it replaces, so calling <see cref="GetBuffer"/> regularly on a growing stream copies and allocates a
/// number of bytes proportional to its length.
/// </para>
/// <para>
/// Because the storage is a chain of blocks rather than one array, the stream is not bounded by
/// <see cref="Array.MaxLength"/>: it can hold as many bytes as memory allows. The members that have to materialize
/// the contents as a single array (<see cref="ToArray"/>, <see cref="GetBuffer"/> and <see cref="TryGetBuffer"/>)
/// are still bounded by it and throw an <see cref="InvalidOperationException"/> on a longer stream.
/// </para>
/// <para>This type is not thread-safe; the shared pool is.</para>
/// </remarks>
public sealed class PooledMemoryStream : MemoryStream, IBufferWriter<byte>
{
    private readonly PooledMemoryStreamOptions _options;
    private readonly List<Segment> _segments;
    private long _length;
    private long _position;
    private long _capacity;
    private bool _isOpen;

    // Mirrors MemoryStream: the byte[] ReadAsync overload hands back the previous task when the count matches, so a
    // sequence of same-sized reads doesn't allocate a Task each time.
    private Task<int>? _lastReadTask;

    // Cursor caching the last located segment so sequential access doesn't re-walk from segment 0 every call.
    // _cursorStart is the logical offset at which segment _cursorIndex begins (sum of Used of earlier segments).
    private int _cursorIndex;
    private long _cursorStart;

    // Index of the segment appends go into. Every segment after it is empty: either blocks reserved ahead of time by
    // EnsureCapacityAtLeast, or the remainder of a reservation the append point has not reached yet. The index only
    // ever moves forward, so segments before it are frozen and the logical order of the data is the segment order.
    private int _appendIndex;

    // The array last handed out by GetBuffer/TryGetBuffer, which is always part of the chain. The caller may still hold
    // it, so it must not go back to the shared pool, where another stream could rent it, until the stream is disposed.
    // When the chain stops using it, it is left to the garbage collector: only the caller knows when it stops reading it.
    private byte[]? _exposedBuffer;

    // The stream wrote nothing to _exposedBuffer from this offset since it zeroed it, except in the used part of the block.
    // GetBuffer only has to clear up to it, rather than the whole free space each time. The writes of the caller through
    // the array are unknown, and stay.
    private int _exposedBufferDirtyEnd;

    // The array of the last region handed out by IBufferWriter.GetMemory/GetSpan. Until Advance, the block holding it
    // is empty, so without this the stream would see an unused block it can give back to the pool while the caller is
    // still writing to it. It is kept out of the pool like the GetBuffer array. The region stops at _writerBufferEnd.
    private byte[]? _writerBuffer;
    private int _writerBufferEnd;

    // The arrays pending CopyToAsync writes are reading, one entry per write (overlapping copies can write the same
    // array). The destination may read an array until its write completes, so nothing gives it back to the shared pool
    // meanwhile: SetLength, GetBuffer and Dispose move it to _copyBuffersToReturn, from which the last pending write
    // reading it returns it to the pool. A write can complete on another thread than the one using or disposing the
    // stream, so both lists are only accessed under _copyBuffersLock.
    private readonly Lock _copyBuffersLock = new();
    private List<byte[]>? _copyBuffers;
    private List<byte[]>? _copyBuffersToReturn;

    // The CopyToAsync calls in progress, so that truncating the stream also shortens what they still have to copy. Only
    // accessed under _copyBuffersLock, for the same reason.
    private List<PendingCopy>? _pendingCopies;

    /// <summary>Initializes a new instance using <see cref="PooledMemoryStreamOptions.Default"/>.</summary>
    public PooledMemoryStream()
        : this(PooledMemoryStreamOptions.Default, initialCapacity: 0)
    {
    }

    /// <summary>Initializes a new instance using <see cref="PooledMemoryStreamOptions.Default"/> and reserves at least <paramref name="initialCapacity"/> bytes.</summary>
    public PooledMemoryStream(int initialCapacity)
        : this(PooledMemoryStreamOptions.Default, initialCapacity)
    {
    }

    /// <summary>Initializes a new instance using the specified <paramref name="options"/>.</summary>
    public PooledMemoryStream(PooledMemoryStreamOptions options)
        : this(options, initialCapacity: 0)
    {
    }

    /// <summary>Initializes a new instance using the specified <paramref name="options"/> and reserves at least <paramref name="initialCapacity"/> bytes.</summary>
    public PooledMemoryStream(PooledMemoryStreamOptions options, int initialCapacity)
        : base(Array.Empty<byte>())
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);

        options.Freeze();
        _options = options;
        _segments = [];
        _isOpen = true;

        if (initialCapacity > 0)
            EnsureCapacityAtLeast(initialCapacity);
    }

    /// <inheritdoc />
    public override bool CanRead => _isOpen;

    /// <inheritdoc />
    public override bool CanSeek => _isOpen;

    /// <inheritdoc />
    public override bool CanWrite => _isOpen;

    /// <inheritdoc />
    public override long Length
    {
        get
        {
            EnsureOpen();
            return _length;
        }
    }

    /// <inheritdoc />
    public override long Position
    {
        get
        {
            EnsureOpen();
            return _position;
        }
        set
        {
            EnsureOpen();
            ArgumentOutOfRangeException.ThrowIfNegative(value);

            _position = value;
        }
    }

    /// <inheritdoc />
    public override int Capacity
    {
        get
        {
            EnsureOpen();

            // _capacity is a long and the stream is not bounded by Array.MaxLength, so the capacity can exceed the
            // range of this int property. Clamp rather than wrap to a negative value; a getter that throws would be
            // worse.
            return _capacity > int.MaxValue ? int.MaxValue : (int)_capacity;
        }
        set
        {
            EnsureOpen();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfLessThan(value, _length);

            if (value > _capacity)
            {
                EnsureCapacityAtLeast(value);
            }
            else
            {
                TrimTrailingEmptySegments(value);
                ResetCursor();
            }
        }
    }

    /// <inheritdoc />
    public override void Flush()
    {
    }

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken)
        => cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : Task.CompletedTask;

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin loc)
    {
        EnsureOpen();

        var origin = loc switch
        {
            SeekOrigin.Begin => 0L,
            SeekOrigin.Current => _position,
            SeekOrigin.End => _length,
            _ => throw new ArgumentException("Invalid seek origin.", nameof(loc)),
        };

        // The position is not bounded by Array.MaxLength, so the only limit left is the range of Int64. The origin is
        // never negative, so only a positive offset can overflow.
        if (offset > 0 && origin > long.MaxValue - offset)
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "The resulting position would be greater than Int64.MaxValue.");

        var newPosition = origin + offset;
        if (newPosition < 0)
            throw new IOException("An attempt was made to move the position before the beginning of the stream.");

        _position = newPosition;
        return newPosition;
    }

    /// <inheritdoc />
    public override void SetLength(long value)
    {
        EnsureOpen();
        ArgumentOutOfRangeException.ThrowIfNegative(value);

        if (value > _length)
        {
            ExtendLengthWithZeros(value);
        }
        else if (value < _length)
        {
            Truncate(value);
        }

        // MemoryStream clamps the position to the new length when it would otherwise be past the end.
        if (_position > value)
        {
            _position = value;
        }
    }

    /// <inheritdoc />
    public override int ReadByte()
    {
        EnsureOpen();
        var position = _position;
        if (position >= _length)
            return -1;

        // Fast path: the byte is in the segment of the cursor, so Locate would not move it. A position before the segment
        // wraps to a large value, so a single comparison checks both bounds.
        var segments = CollectionsMarshal.AsSpan(_segments);
        if ((uint)_cursorIndex < (uint)segments.Length)
        {
            ref readonly var segment = ref segments[_cursorIndex];
            var relative = position - _cursorStart;
            if ((ulong)relative < (ulong)segment.Used)
            {
                _position = position + 1;
                return segment.Array[(int)relative];
            }
        }

        return ReadByteSlow();
    }

    // Not in ReadByte: the out variables of Locate would make the stack frame of the fast path larger
    private int ReadByteSlow()
    {
        Locate(_position, out var segmentIndex, out var offset);
        var value = _segments[segmentIndex].Array[offset];
        _position++;
        return value;
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadCore(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override int Read(Span<byte> buffer) => ReadCore(buffer);

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<int>(cancellationToken);

        try
        {
            var read = Read(buffer, offset, count);
            var lastTask = _lastReadTask;
            return lastTask is not null && lastTask.Result == read ? lastTask : (_lastReadTask = Task.FromResult(read));
        }
        catch (Exception ex)
        {
            return Task.FromException<int>(ex);
        }
    }

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<int>(cancellationToken);

        try
        {
            return new ValueTask<int>(ReadCore(buffer.Span));
        }
        catch (Exception ex)
        {
            return ValueTask.FromException<int>(ex);
        }
    }

    /// <inheritdoc />
    public override void WriteByte(byte value)
    {
        EnsureOpen();
        if (_position == _length)
        {
            if (_length == long.MaxValue)
                throw new IOException("Stream was too long.");

            var index = EnsureAppendCapacity();
            ref var segment = ref CollectionsMarshal.AsSpan(_segments)[index];
            segment.Array[segment.Used] = value;
            segment.Used++;
            _length++;
            _position++;
        }
        else
        {
            Span<byte> single = [value];
            WriteCore(single);
        }
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        EnsureOpen();
        WriteCore(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc />
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        EnsureOpen();
        WriteCore(buffer);
    }

    /// <inheritdoc />
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        try
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            return Task.FromException(ex);
        }
    }

    /// <inheritdoc />
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);

        try
        {
            EnsureOpen();
            WriteCore(buffer.Span);
            return ValueTask.CompletedTask;
        }
        catch (Exception ex)
        {
            return ValueTask.FromException(ex);
        }
    }

    /// <inheritdoc />
    public override void CopyTo(Stream destination, int bufferSize)
    {
        ValidateCopyToArguments(destination, bufferSize);
        EnsureOpen();
        if (_position >= _length)
            return;

        // Move the position to the end before writing, as MemoryStream does: when the destination writes to this stream
        // (the stream itself, or a wrapper), the data is appended. The end is fixed first to not copy the appended data.
        var current = _position;
        var end = _length;
        _position = end;
        CopyRangeTo(destination, current, end);
    }

    /// <inheritdoc />
    public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        // Validate before entering the state machine so bad arguments throw synchronously, as MemoryStream does.
        ValidateCopyToArguments(destination, bufferSize);
        EnsureOpen();

        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        if (_position >= _length)
            return Task.CompletedTask;

        return CopyToAsyncCore(destination, cancellationToken);
    }

    private async Task CopyToAsyncCore(Stream destination, CancellationToken cancellationToken)
    {
        // See CopyTo: the destination may write to this stream
        var current = _position;
        var pendingCopy = new PendingCopy { End = _length };
        _position = _length;
        lock (_copyBuffersLock)
        {
            (_pendingCopies ??= []).Add(pendingCopy);
        }

        try
        {
            // Locate the next chunk after each write: the segments may have changed while the write was pending
            while (current < pendingCopy.End)
            {
                Locate(current, out var segmentIndex, out var offset);
                var segment = _segments[segmentIndex];
                var chunk = (int)Math.Min(segment.Used - offset, pendingCopy.End - current);
                lock (_copyBuffersLock)
                {
                    (_copyBuffers ??= []).Add(segment.Array);
                }

                try
                {
                    await destination.WriteAsync(segment.Array.AsMemory(offset, chunk), cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    CompleteCopyWrite(segment.Array);
                }

                EnsureOpen();
                current += chunk;
            }
        }
        finally
        {
            lock (_copyBuffersLock)
            {
                _pendingCopies.Remove(pendingCopy);
            }
        }
    }

    /// <summary>Writes the entire contents of this stream to another stream, regardless of the current position.</summary>
    public override void WriteTo(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        EnsureOpen();

        // MemoryStream writes its contents even when they are empty, which extends a destination positioned after its end
        if (_length == 0)
        {
            stream.Write(Array.Empty<byte>(), 0, 0);
            return;
        }

        // Writing the first blocks over this stream would change the next ones before they are written
        if (ReferenceEquals(stream, this) && _position < _length)
        {
            using var snapshot = new PooledMemoryStream(_options);
            CopyRangeTo(snapshot, 0, _length);
            snapshot.CopyRangeTo(this, 0, snapshot._length);
            return;
        }

        CopyRangeTo(stream, 0, _length);
    }

    private void CopyRangeTo(Stream destination, long start, long end)
    {
        // Locate the next chunk after each write: the destination may write to this stream, which can add segments
        while (start < Math.Min(end, _length))
        {
            Locate(start, out var segmentIndex, out var offset);
            var segment = _segments[segmentIndex];
            var chunk = (int)Math.Min(segment.Used - offset, end - start);
            destination.Write(segment.Array, offset, chunk);
            start += chunk;
        }
    }

    /// <summary>Returns a new array containing the contents of the stream.</summary>
    /// <exception cref="InvalidOperationException">The stream is longer than <see cref="Array.MaxLength"/>.</exception>
    public override byte[] ToArray()
    {
        EnsureOpen();
        ThrowIfLongerThanAnArray();
        // CopyAllTo overwrites every byte of the array.
        var result = unsafe(GC.AllocateUninitializedArray<byte>((int)_length));
        CopyAllTo(result);
        return result;
    }

    /// <summary>
    /// Consolidates the stream contents into a single contiguous array and returns it. The returned array may be
    /// larger than <see cref="Length"/>; only the first <see cref="Length"/> bytes are valid. The array is owned by
    /// the stream and is returned to the pool when the stream is disposed, not before: if a later operation replaces
    /// it, it stays valid but no longer reflects the contents of the stream, and it never goes back to the pool.
    /// </summary>
    /// <remarks>
    /// The stream zeroes the bytes past <see cref="Length"/>, so the array never contains data left by another stream. The
    /// bytes the caller writes there through the array are not tracked: they can still be there after the next call.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The stream is longer than <see cref="Array.MaxLength"/>.</exception>
    public override byte[] GetBuffer()
    {
        EnsureOpen();
        return Consolidate();
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The stream is longer than <see cref="Array.MaxLength"/>.</exception>
    public override bool TryGetBuffer(out ArraySegment<byte> buffer)
    {
        EnsureOpen();
        var array = Consolidate();
        buffer = new ArraySegment<byte>(array, 0, (int)_length);
        return true;
    }

    void IBufferWriter<byte>.Advance(int count)
    {
        EnsureOpen();
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (count == 0)
        {
            _writerBuffer = null;
            return;
        }

        if (_appendIndex >= _segments.Count || count > GetAdvanceLimit(_segments[_appendIndex]))
            throw new InvalidOperationException("Cannot advance past the end of the reserved buffer.");

        // Subtract rather than add: _length + count can overflow long on a stream near Int64.MaxValue.
        if (_length > long.MaxValue - count)
            throw new IOException("Stream was too long.");

        CollectionsMarshal.AsSpan(_segments)[_appendIndex].Used += count;
        _length += count;
        _position = _length;

        // The IBufferWriter contract ends the use of the region here: the caller asks for a new one to write more
        _writerBuffer = null;
    }

    /// <summary>
    /// Returns a contiguous region of memory to write to. Data written through <see cref="IBufferWriter{T}"/> is
    /// always appended at the end of the stream (after <see cref="Length"/>); after <c>Advance</c>, the
    /// <see cref="Position"/> is moved to the new end.
    /// </summary>
    Memory<byte> IBufferWriter<byte>.GetMemory(int sizeHint)
    {
        var segment = _segments[ReserveTail(sizeHint)];
        return segment.Array.AsMemory(segment.Used, HandOutWriterRegion(segment, sizeHint));
    }

    /// <inheritdoc cref="IBufferWriter{T}.GetSpan" />
    Span<byte> IBufferWriter<byte>.GetSpan(int sizeHint)
    {
        var segment = _segments[ReserveTail(sizeHint)];
        return segment.Array.AsSpan(segment.Used, HandOutWriterRegion(segment, sizeHint));
    }

    private int HandOutWriterRegion(in Segment segment, int sizeHint)
    {
        var length = _options.GetWriterRegionSize(sizeHint, segment.Array.Length - segment.Used);
        _writerBuffer = segment.Array;
        _writerBufferEnd = segment.Used + length;

        // The caller can write to the whole region, whatever the number of bytes it advances by
        if (ReferenceEquals(segment.Array, _exposedBuffer))
            _exposedBufferDirtyEnd = Math.Max(_exposedBufferDirtyEnd, _writerBufferEnd);

        return length;
    }

    private int GetAdvanceLimit(in Segment segment)
    {
        var end = ReferenceEquals(segment.Array, _writerBuffer) ? _writerBufferEnd : segment.Array.Length;
        return end - segment.Used;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (_isOpen)
        {
            _isOpen = false;

            lock (_copyBuffersLock)
            {
                foreach (var segment in _segments)
                    ReturnToPoolUnlessCopyIsPending(segment.Array);
            }

            _segments.Clear();
            _exposedBuffer = null;
            _writerBuffer = null;
            _length = 0;
            _position = 0;
            _capacity = 0;
            _appendIndex = 0;
            ResetCursor();
        }

        base.Dispose(disposing);
    }

    private int ReadCore(Span<byte> destination)
    {
        EnsureOpen();
        if (destination.IsEmpty || _position >= _length)
            return 0;

        var available = _length - _position;
        var toRead = (int)Math.Min(available, destination.Length);
        var segments = CollectionsMarshal.AsSpan(_segments);

        // Fast path: all the bytes are in the segment of the cursor, so Locate would not move it (see ReadByte)
        if ((uint)_cursorIndex < (uint)segments.Length)
        {
            ref readonly var segment = ref segments[_cursorIndex];
            var relative = _position - _cursorStart;
            if ((ulong)relative < (ulong)segment.Used && segment.Used - (int)relative >= toRead)
            {
                segment.Array.AsSpan((int)relative, toRead).CopyTo(destination);
                _position += toRead;
                return toRead;
            }
        }

        Locate(_position, out var segmentIndex, out var offset);

        var read = 0;
        while (read < toRead)
        {
            ref readonly var segment = ref segments[segmentIndex];
            var chunk = Math.Min(segment.Used - offset, toRead - read);
            segment.Array.AsSpan(offset, chunk).CopyTo(destination.Slice(read));
            read += chunk;
            offset += chunk;
            if (offset == segment.Used)
            {
                segmentIndex++;
                offset = 0;
            }
        }

        _position += read;
        return read;
    }

    private void WriteCore(ReadOnlySpan<byte> source)
    {
        // Subtract rather than add: _position + source.Length can overflow long for a far-out position.
        if (_position > long.MaxValue - source.Length)
            throw new IOException("Stream was too long.");

        // Fast path: append to the current block when everything fits. This is a single copy, so the source can overlap
        // the destination.
        if (_position == _length && !source.IsEmpty)
        {
            var segments = CollectionsMarshal.AsSpan(_segments);
            if ((uint)_appendIndex < (uint)segments.Length)
            {
                ref var segment = ref segments[_appendIndex];
                if (segment.Array.Length - segment.Used >= source.Length)
                {
                    source.CopyTo(segment.Array.AsSpan(segment.Used));
                    segment.Used += source.Length;
                    _length += source.Length;
                    _position = _length;
                    return;
                }
            }
        }

        WriteCoreSlow(source);
    }

    private void WriteCoreSlow(ReadOnlySpan<byte> source)
    {
        // The source can be a part of this stream (GetBuffer). A single copy supports overlapping regions, but writing one
        // region must not change the part of the source the next copies read, so that part is copied aside first.
        byte[]? sourceCopy = null;
        try
        {
            // An empty write extends the stream too, as with MemoryStream.
            if (_position > _length)
            {
                if (OverlapsGap(source, _position - _length))
                    source = Detach(source, ref sourceCopy);

                ExtendLengthWithZeros(_position);
            }

            // Phase 1: overwrite bytes that already exist in [position, length).
            if (_position < _length && !source.IsEmpty)
            {
                Locate(_position, out var segmentIndex, out var offset);
                while (!source.IsEmpty && _position < _length)
                {
                    var segment = _segments[segmentIndex];
                    var toCopy = Math.Min(segment.Used - offset, source.Length);
                    var destination = segment.Array.AsSpan(offset, toCopy);
                    if (source.Slice(toCopy).Overlaps(destination))
                        source = Detach(source, ref sourceCopy);

                    source.Slice(0, toCopy).CopyTo(destination);
                    source = source.Slice(toCopy);
                    _position += toCopy;
                    offset += toCopy;
                    if (offset == segment.Used)
                    {
                        segmentIndex++;
                        offset = 0;
                    }
                }
            }

            // Phase 2: append the remaining bytes at the end of the stream.
            while (!source.IsEmpty)
            {
                // EnsureAppendCapacity may grow the list, so resolve the index before taking the span/ref.
                var index = EnsureAppendCapacity();
                ref var segment = ref CollectionsMarshal.AsSpan(_segments)[index];
                var toCopy = Math.Min(segment.Array.Length - segment.Used, source.Length);
                var destination = segment.Array.AsSpan(segment.Used, toCopy);
                if (source.Slice(toCopy).Overlaps(destination))
                    source = Detach(source, ref sourceCopy);

                source.Slice(0, toCopy).CopyTo(destination);
                source = source.Slice(toCopy);
                segment.Used += toCopy;
                _length += toCopy;
                _position += toCopy;
            }
        }
        finally
        {
            if (sourceCopy is not null)
                ReturnToPool(sourceCopy);
        }
    }

    // Once the source is copied it no longer overlaps the stream, so a write needs at most one copy
    private ReadOnlySpan<byte> Detach(ReadOnlySpan<byte> source, scoped ref byte[]? sourceCopy)
    {
        sourceCopy = RentFromPool(_options.GetContiguousBlockSize(source.Length));
        source.CopyTo(sourceCopy);
        return sourceCopy.AsSpan(0, source.Length);
    }

    // Indicates whether the source overlaps the free space ExtendLengthWithZeros clears to extend the stream
    private bool OverlapsGap(ReadOnlySpan<byte> source, long gap)
    {
        for (var i = _appendIndex; i < _segments.Count && gap > 0; i++)
        {
            var segment = _segments[i];
            var length = (int)Math.Min(segment.Array.Length - segment.Used, gap);
            if (source.Overlaps(segment.Array.AsSpan(segment.Used, length)))
                return true;

            gap -= length;
        }

        return false;
    }

    private void ExtendLengthWithZeros(long target)
    {
        while (_length < target)
        {
            var index = EnsureAppendCapacity();
            ref var segment = ref CollectionsMarshal.AsSpan(_segments)[index];
            var offset = segment.Used;
            var room = segment.Array.Length - offset;
            var toZero = (int)Math.Min(room, target - _length);
            Array.Clear(segment.Array, offset, toZero);
            segment.Used += toZero;
            _length += toZero;
        }
    }

    private int ReserveTail(int sizeHint)
    {
        EnsureOpen();
        if (sizeHint < 0)
            throw new ArgumentOutOfRangeException(nameof(sizeHint), sizeHint, "The size hint must be greater than or equal to 0.");

        var needed = Math.Max(sizeHint, 1);

        if (_appendIndex < _segments.Count)
        {
            var current = _segments[_appendIndex];
            if (current.Array.Length - current.Used >= needed)
                return _appendIndex;

            // The region has to be contiguous, so the only other candidate is the next reserved block. Move on to it
            // only when the current one already holds data: skipping an empty block would strand its capacity, and
            // inserting the new block in front of it keeps it available for later appends instead.
            if (current.Used > 0 && _appendIndex + 1 < _segments.Count && _segments[_appendIndex + 1].Array.Length >= needed)
                return ++_appendIndex;
        }

        var desired = Math.Max(needed, _options.GetBlockSize(_capacity));
        return AddAppendSegment(_options.GetContiguousBlockSize(desired));
    }

    private int EnsureAppendCapacity()
    {
        // Walk forward through the blocks reserved after the append point instead of always targeting the last one:
        // otherwise every block a reservation rented but the last stays empty and the stream grows past its capacity.
        while (_appendIndex < _segments.Count)
        {
            var segment = _segments[_appendIndex];
            if (segment.Used < segment.Array.Length)
                return _appendIndex;

            _appendIndex++;
        }

        return AddAppendSegment(_options.GetBlockSize(_capacity));
    }

    private int AddAppendSegment(int size)
    {
        // The new block belongs at the append point, which is not necessarily the end of the chain: blocks reserved
        // by EnsureCapacityAtLeast sit after it and have to stay usable rather than be stranded behind the new one.
        var index = _appendIndex < _segments.Count && _segments[_appendIndex].Used > 0 ? _appendIndex + 1 : _appendIndex;
        var array = RentFromPool(size);
        if (index < _segments.Count)
        {
            // Inserting shifts every later segment, and the cursor caches an index.
            _segments.Insert(index, new Segment(array));
            ResetCursor();
        }
        else
        {
            _segments.Add(new Segment(array));
        }

        _capacity += array.Length;
        _appendIndex = index;
        return index;
    }

    private void AddReservedSegment(int size)
    {
        var array = RentFromPool(size);
        _segments.Add(new Segment(array));
        _capacity += array.Length;
    }

    private void EnsureCapacityAtLeast(long target)
    {
        // Compose the reservation out of configured tiers instead of rounding the whole thing up to the next one:
        // GetContiguousBlockSize(70_000) is 1 MiB, so a 70 KB reservation used to allocate 15x what was asked for.
        while (_capacity < target)
        {
            AddReservedSegment(_options.GetReservationBlockSize(target - _capacity));
        }
    }

    private void TrimTrailingEmptySegments(long targetCapacity)
    {
        while (_segments.Count > 0)
        {
            // The arrays handed out by GetBuffer and IBufferWriter cannot go back to the pool yet, so keep using them as
            // storage rather than leaving them to the garbage collector: the capacity stays at least the requested value.
            var last = _segments[^1];
            if (last.Used != 0 || _capacity - last.Array.Length < targetCapacity || IsHandedOut(last.Array))
                break;

            _capacity -= last.Array.Length;
            _segments.RemoveAt(_segments.Count - 1);
            ReturnToPool(last.Array);
        }

        // Only empty trailing blocks are dropped, so whatever is left last still holds data and can host appends.
        if (_appendIndex >= _segments.Count)
            _appendIndex = Math.Max(_segments.Count - 1, 0);
    }

    private void Truncate(long value)
    {
        ResetCursor();
        lock (_copyBuffersLock)
        {
            if (_pendingCopies is not null)
            {
                foreach (var pendingCopy in _pendingCopies)
                    pendingCopy.End = Math.Min(pendingCopy.End, value);
            }
        }

        long cumulative = 0;
        for (var i = 0; i < _segments.Count; i++)
        {
            var segment = _segments[i];
            if (value <= cumulative + segment.Used)
            {
                var newUsed = (int)(value - cumulative);
                var firstRemoved = newUsed == 0 ? i : i + 1;
                byte[]? exposed = null;
                byte[]? writerBuffer = null;
                for (var j = _segments.Count - 1; j >= firstRemoved; j--)
                {
                    var array = _segments[j].Array;
                    var used = _segments[j].Used;
                    _segments.RemoveAt(j);
                    if (IsCopyPending(array))
                    {
                        // Unlike the arrays below, it must not be reused as storage: the next writes would change
                        // the bytes the destination of the copy has not read yet
                        _capacity -= array.Length;
                        ReleaseArray(array);
                    }
                    else if (ReferenceEquals(array, _exposedBuffer))
                    {
                        exposed = array;
                        _exposedBufferDirtyEnd = Math.Max(_exposedBufferDirtyEnd, used);
                    }
                    else if (ReferenceEquals(array, _writerBuffer))
                    {
                        writerBuffer = array;
                    }
                    else
                    {
                        _capacity -= array.Length;
                        ReturnToPool(array);
                    }
                }

                if (newUsed > 0)
                {
                    if (ReferenceEquals(segment.Array, _exposedBuffer))
                        _exposedBufferDirtyEnd = Math.Max(_exposedBufferDirtyEnd, segment.Used);

                    CollectionsMarshal.AsSpan(_segments)[i].Used = newUsed;
                }

                _length = value;
                _appendIndex = Math.Max(_segments.Count - 1, 0);

                // The arrays handed out by GetBuffer and IBufferWriter cannot go back to the pool yet. Keep them as
                // empty blocks after the append point instead, like MemoryStream keeps its buffer: the stream reuses
                // them for the next writes rather than allocating one more array per cycle.
                if (exposed is not null)
                {
                    _segments.Add(new Segment(exposed));
                }

                if (writerBuffer is not null)
                {
                    _segments.Add(new Segment(writerBuffer));
                }

                return;
            }

            cumulative += segment.Used;
        }
    }

    private byte[] Consolidate()
    {
        ThrowIfLongerThanAnArray();
        if (_length == 0)
            return Array.Empty<byte>();

        // The blocks after the first one can be empty: they are only reserved. When one of them is the array of an earlier
        // call, consolidate anyway, so that the chain never holds two arrays the caller may use.
        var first = _segments[0];
        if (first.Used == _length && (_exposedBuffer is null || ReferenceEquals(first.Array, _exposedBuffer)))
            return Expose(first.Array);

        // The array of an earlier call is too small. Grow geometrically, as MemoryStream does: the total cost of the
        // copies stays linear when the caller looks at the contents of a growing stream regularly.
        var minimumSize = _length;
        if (_exposedBuffer is not null)
            minimumSize = Math.Clamp(_exposedBuffer.Length * 2L, minimumSize, Array.MaxLength);

        var array = RentFromPool(_options.GetContiguousBlockSize((int)minimumSize));
        CopyAllTo(array);

        foreach (var segment in _segments)
            ReleaseArray(segment.Array);

        _segments.Clear();
        _capacity = 0;

        _segments.Add(new Segment(array) { Used = (int)_length });
        _capacity = array.Length;
        _appendIndex = 0;
        ResetCursor();
        return Expose(array);
    }

    private byte[] Expose(byte[] array)
    {
        // GetBuffer/TryGetBuffer hand out the whole array, not just [0, Length). Arrays come from a pool shared by
        // every instance, so the region past Length would otherwise expose whatever its previous tenant wrote.
        // Clear only what may have changed since the last call: the free space can be as large as the contents, so
        // clearing all of it each time would make the calls quadratic on a growing stream.
        var length = (int)_length;
        var dirtyEnd = ReferenceEquals(array, _exposedBuffer) ? _exposedBufferDirtyEnd : array.Length;
        if (dirtyEnd > length)
            Array.Clear(array, length, dirtyEnd - length);

        // The caller of GetSpan/GetMemory can still write to its region
        _exposedBufferDirtyEnd = ReferenceEquals(array, _writerBuffer) ? Math.Max(length, _writerBufferEnd) : length;
        _exposedBuffer = array;
        return array;
    }

    // Gives back an array the open stream no longer uses. The ones handed out by GetBuffer/TryGetBuffer and by
    // IBufferWriter are left to the garbage collector instead, since the caller may still be using them. Do not keep a
    // reference to them to return them later: that would keep every array of a growing stream alive.
    private void ReleaseArray(byte[] array)
    {
        var isExposed = ReferenceEquals(array, _exposedBuffer);
        if (isExposed)
            _exposedBuffer = null;

        var isWriterBuffer = ReferenceEquals(array, _writerBuffer);
        if (isWriterBuffer)
            _writerBuffer = null;

        if (isExposed || isWriterBuffer)
            return;

        lock (_copyBuffersLock)
        {
            ReturnToPoolUnlessCopyIsPending(array);
        }
    }

    private bool IsHandedOut(byte[] array) => ReferenceEquals(array, _exposedBuffer) || ReferenceEquals(array, _writerBuffer) || IsCopyPending(array);

    private bool IsCopyPending(byte[] array)
    {
        lock (_copyBuffersLock)
        {
            return _copyBuffers is not null && ContainsReference(_copyBuffers, array);
        }
    }

    // Called under _copyBuffersLock: a pending CopyToAsync write may still be reading the array, so the last one to
    // complete returns it to the pool instead
    private void ReturnToPoolUnlessCopyIsPending(byte[] array)
    {
        if (_copyBuffers is not null && ContainsReference(_copyBuffers, array))
        {
            (_copyBuffersToReturn ??= []).Add(array);
        }
        else
        {
            ReturnToPool(array);
        }
    }

    private void CompleteCopyWrite(byte[] array)
    {
        var returnToPool = false;
        lock (_copyBuffersLock)
        {
            RemoveReference(_copyBuffers!, array);

            // The stream stopped using the array while the destination could still read it, and left it to the last
            // pending write
            if (_copyBuffersToReturn is not null && !ContainsReference(_copyBuffers!, array))
            {
                returnToPool = RemoveReference(_copyBuffersToReturn, array);
            }
        }

        if (returnToPool)
        {
            ReturnToPool(array);
        }
    }

    // List<T>.Contains and Remove compare arrays with EqualityComparer<byte[]>.Default, which is reference equality,
    // but spell it out: the ownership of pooled arrays must never depend on a value comparison
    private static bool ContainsReference(List<byte[]> arrays, byte[] array)
    {
        foreach (var item in arrays)
        {
            if (ReferenceEquals(item, array))
                return true;
        }

        return false;
    }

    private static bool RemoveReference(List<byte[]> arrays, byte[] array)
    {
        for (var i = 0; i < arrays.Count; i++)
        {
            if (ReferenceEquals(arrays[i], array))
            {
                arrays.RemoveAt(i);
                return true;
            }
        }

        return false;
    }

    private void CopyAllTo(Span<byte> destination)
    {
        var position = 0;
        foreach (ref readonly var segment in CollectionsMarshal.AsSpan(_segments))
        {
            if (segment.Used > 0)
            {
                segment.Array.AsSpan(0, segment.Used).CopyTo(destination.Slice(position));
                position += segment.Used;
            }
        }
    }

    private byte[] RentFromPool(int size) => PooledBufferPool.Shared.Rent(size, _options.IsOversized(size));

    private void ReturnToPool(byte[] array)
    {
        PooledBufferPool.Shared.Return(array, _options.IsOversized(array.Length), _options.MaxRetainedBytesPerBucket, _options.ClearOnReturn);
    }

    private void Locate(long position, out int segmentIndex, out int offset)
    {
        // Resume from the cached cursor for forward/sequential access; fall back to walking from the start.
        int i;
        long cumulative;
        if (_cursorIndex < _segments.Count && position >= _cursorStart)
        {
            i = _cursorIndex;
            cumulative = _cursorStart;
        }
        else
        {
            i = 0;
            cumulative = 0;
        }

        var segments = CollectionsMarshal.AsSpan(_segments);
        for (; i < segments.Length; i++)
        {
            var used = segments[i].Used;
            if (position < cumulative + used)
            {
                segmentIndex = i;
                offset = (int)(position - cumulative);
                _cursorIndex = i;
                _cursorStart = cumulative;
                return;
            }

            cumulative += used;
        }

        segmentIndex = segments.Length;
        offset = 0;
    }

    private void ResetCursor()
    {
        _cursorIndex = 0;
        _cursorStart = 0;
    }

    // The stream itself is not bounded by Array.MaxLength, but the members handing back a single byte[] are.
    private void ThrowIfLongerThanAnArray()
    {
        if (_length > Array.MaxLength)
            throw new InvalidOperationException("The stream is longer than Array.MaxLength and cannot be represented as a single array.");
    }

    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(!_isOpen, this);
    }

    private sealed class PendingCopy
    {
        // The position in the stream where the copy stops
        public long End { get; set; }
    }

    // Mutable value type stored inline in the segment list, so no per-block wrapper object is allocated.
    // Mutate 'Used' in place through CollectionsMarshal.AsSpan(_segments); a plain indexer read returns a copy.
    private struct Segment(byte[] array)
    {
        public readonly byte[] Array = array;
        public int Used;
    }
}
