using Meziantou.Framework.WasmEngine.Components.Runtime;

namespace Meziantou.Framework.WasmEngine.Components;

/// <summary>
/// The readable end of a <c>stream</c> held by the host: the host reads the values that a component writes. Use it on the
/// thread of the store (in the functions of the host, whose continuations run there).
/// </summary>
public sealed class ComponentStreamReader : IDisposable
{
    private readonly ReadableStreamEnd _end;
    private bool _isReading;
    private bool _disposed;

    internal ComponentStreamReader(ReadableStreamEnd end)
    {
        _end = end;
    }

    /// <summary>Gets the type of the elements, or null.</summary>
    public ComponentValueType? ElementType => _end.ElementType;

    /// <summary>Gets whether the writer dropped its end: no more values will be read.</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>Reads up to <paramref name="maxCount"/> values: returns when the writer writes values, or drops its end (an empty array). Wait for the end of a read before the next one.</summary>
    /// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
    /// <exception cref="InvalidOperationException">Another read of this reader is in progress.</exception>
    public async ValueTask<ComponentValue[]> ReadAsync(int maxCount, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCount);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsCompleted)
            return [];

        var buffer = new HostWritableBuffer(_end.ElementType, maxCount);
        await CopyAsync(buffer, cancellationToken).ConfigureAwait(true);
        return [.. buffer.Received];
    }

    private async ValueTask CopyAsync(IWritableBuffer buffer, CancellationToken cancellationToken)
    {
        HostEnds.Start(ref _isReading);
        try
        {
            if (await HostEnds.CopyAsync(_end, buffer, cancellationToken).ConfigureAwait(true) == CopyResult.Dropped)
            {
                IsCompleted = true;
            }
        }
        finally
        {
            _isReading = false;
        }
    }

    /// <summary>
    /// Reads bytes of a <c>stream&lt;u8&gt;</c>: returns the number of bytes read, 0 when the writer dropped its end. The bytes are
    /// copied from the memory of the component to <paramref name="destination"/>, without a value for each byte: do not use
    /// <paramref name="destination"/> until the read ends. Wait for the end of a read before the next one.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
    /// <exception cref="InvalidOperationException">Another read of this reader is in progress.</exception>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (destination.IsEmpty)
            return 0;

        if (ElementType?.Kind == ComponentValueTypeKind.U8)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsCompleted)
                return 0;

            var buffer = new HostWritableByteBuffer(ElementType, destination);
            await CopyAsync(buffer, cancellationToken).ConfigureAwait(true);
            return buffer.Progress;
        }

        var values = await ReadAsync(destination.Length, cancellationToken).ConfigureAwait(true);
        for (var i = 0; i < values.Length; i++)
        {
            destination.Span[i] = values[i].AsU8();
        }

        return values.Length;
    }

    /// <summary>Drops the readable end: the writer cannot write anymore.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (!_end.CopyingOrCancelling)
        {
            _end.Drop();
        }
    }
}

/// <summary>The writable end of a <c>stream</c> held by the host: the host writes values that a component reads.</summary>
public sealed class ComponentStreamWriter : IDisposable
{
    private readonly WritableStreamEnd _end;
    private readonly CancellationTokenSource _readerDropped = new();
    private Action? _readerChanged;
    private bool _isWriting;
    private bool _disposed;

    private ComponentStreamWriter(WritableStreamEnd end)
    {
        _end = end;
        end.OtherWaits = () => _readerChanged?.Invoke();
        end.OtherDropped = () =>
        {
            IsReaderDropped = true;
            _readerChanged?.Invoke();
            if (!_disposed)
            {
                _readerDropped.Cancel();
            }
        };
    }

    /// <summary>Creates a stream: the host writes to the writer, and gives the readable end to a component.</summary>
    /// <param name="elementType">The type of the elements, or null.</param>
    /// <param name="readable">The readable end, to give to a component as a value of type <c>stream</c>.</param>
    public static ComponentStreamWriter Create(ComponentValueType? elementType, out ComponentValue readable)
    {
        var (reader, writer) = ComponentStreams.NewStream(elementType, owner: null);
        readable = ComponentValue.FromStreamEnd(reader);
        return new ComponentStreamWriter(writer);
    }

    /// <summary>Gets whether the reader dropped its end: no more values can be written.</summary>
    public bool IsReaderDropped { get; private set; }

    /// <summary>
    /// Gets a token that is cancelled when the reader drops its end, such as to stop an operation of the host that produces
    /// the values (the reception of a socket). The token is cancelled on the thread of the store.
    /// </summary>
    public CancellationToken ReaderDroppedToken => _readerDropped.Token;

    /// <summary>
    /// Waits until the reader reads the stream: the host can then get the values (from a file, a socket) and write them, so it
    /// does not get values that nothing reads.
    /// </summary>
    /// <param name="cancellationToken">The token that ends the wait. It can be cancelled on any thread.</param>
    /// <returns>
    /// <see langword="true"/> when a read waits for values; <see langword="false"/> when no read will come (the reader dropped its
    /// end, see <see cref="IsReaderDropped"/>, or the writer is disposed), or when <paramref name="cancellationToken"/> is cancelled.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The method does not change the read: it still waits, until values are written or the writer is disposed. The method
    /// returns at once when a read already waits, so it returns <see langword="true"/> again until something is written.
    /// </para>
    /// <para>
    /// A read of zero elements counts: a component uses it to know when the stream is ready. The next write completes it
    /// without giving it a value, then waits for the read that receives the values. A read that already received values does
    /// not count, even when it asked for more. The component can cancel its read after the method returns: the next write
    /// waits for the next read.
    /// </para>
    /// <para>In the functions of the host, the continuation runs on the thread of the store, as the one of <c>WriteAsync</c>.</para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    public async ValueTask<bool> WaitForReaderAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // The component can cancel its read, or drop its end, before the continuation runs: the state is read again
        while (!_disposed && !IsReaderDropped && !cancellationToken.IsCancellationRequested)
        {
            if (_end.Other is { IsWaiting: true })
                return true;

            await WaitForReaderChangeAsync(cancellationToken).ConfigureAwait(true);
        }

        return false;
    }

    private async Task WaitForReaderChangeAsync(CancellationToken cancellationToken)
    {
        // The continuation is posted to the store as the one of a copy (see HostEnds.CopyAsync)
        TaskCompletionSource completion;
        Action signal;
        if (SynchronizationContext.Current is ComponentSynchronizationContext store)
        {
            completion = new TaskCompletionSource();
            signal = () => store.Post(_ => completion.TrySetResult(), null);
        }
        else
        {
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            signal = () => completion.TrySetResult();
        }

        _readerChanged += signal;
        try
        {
            await using (cancellationToken.Register(signal).ConfigureAwait(true))
            {
                await completion.Task.ConfigureAwait(true);
            }
        }
        finally
        {
            _readerChanged -= signal;
        }
    }

    /// <summary>Writes values: returns the number of values the reader read, which is less than the count when the reader dropped its end. Wait for the end of a write before the next one.</summary>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    /// <exception cref="InvalidOperationException">Another write of this writer is in progress.</exception>
    public ValueTask<int> WriteAsync(ComponentValue[] values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        return WriteAsync(new HostReadableBuffer(_end.ElementType, values), cancellationToken);
    }

    private async ValueTask<int> WriteAsync(IReadableBuffer buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        HostEnds.Start(ref _isWriting);
        try
        {
            while (buffer.Remain > 0 && !IsReaderDropped)
            {
                var result = await HostEnds.CopyAsync(_end, buffer, cancellationToken).ConfigureAwait(true);
                if (result == CopyResult.Dropped)
                {
                    IsReaderDropped = true;
                }
                else if (result == CopyResult.Cancelled)
                {
                    break;
                }
            }
        }
        finally
        {
            _isWriting = false;
        }

        return buffer.Progress;
    }

    /// <summary>
    /// Writes bytes to a <c>stream&lt;u8&gt;</c>: returns the number of bytes the reader read. The bytes are copied from
    /// <paramref name="bytes"/> to the memory of the component, without a value for each byte: do not change
    /// <paramref name="bytes"/> until the write ends. Wait for the end of a write before the next one.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    /// <exception cref="InvalidOperationException">Another write of this writer is in progress.</exception>
    public ValueTask<int> WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        if (_end.ElementType?.Kind == ComponentValueTypeKind.U8)
            return WriteAsync(new HostReadableByteBuffer(_end.ElementType, bytes), cancellationToken);

        var values = new ComponentValue[bytes.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ComponentValue.FromU8(bytes.Span[i]);
        }

        return WriteAsync(values, cancellationToken);
    }

    /// <summary>Drops the writable end: the reader reads the end of the stream.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (!_end.CopyingOrCancelling)
        {
            _end.Drop();
        }

        _readerChanged?.Invoke();
        _readerDropped.Dispose();
    }
}

/// <summary>The readable end of a <c>future</c> held by the host.</summary>
public sealed class ComponentFutureReader : IDisposable
{
    private readonly ReadableFutureEnd _end;
    private bool _isReading;
    private bool _disposed;

    internal ComponentFutureReader(ReadableFutureEnd end)
    {
        _end = end;
    }

    /// <summary>Gets the type of the value, or null.</summary>
    public ComponentValueType? ElementType => _end.ElementType;

    /// <summary>Reads the value: returns it when the writer writes it, or null when the writer drops its end without writing.</summary>
    /// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
    /// <exception cref="InvalidOperationException">Another read of this reader is in progress.</exception>
    public async ValueTask<ComponentValue?> ReadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        HostEnds.Start(ref _isReading);
        try
        {
            var buffer = new HostWritableBuffer(_end.ElementType, 1);
            var result = await HostEnds.CopyAsync(_end, buffer, cancellationToken).ConfigureAwait(true);
            if (result != CopyResult.Completed)
                return null;

            return buffer.Received.Count > 0 ? buffer.Received[0] : ComponentValue.FromRecord();
        }
        finally
        {
            _isReading = false;
        }
    }

    /// <summary>Drops the readable end.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (!_end.CopyingOrCancelling)
        {
            _end.Drop();
        }
    }
}

/// <summary>The writable end of a <c>future</c> held by the host.</summary>
public sealed class ComponentFutureWriter
{
    private readonly WritableFutureEnd _end;
    private bool _written;

    private ComponentFutureWriter(WritableFutureEnd end)
    {
        _end = end;
    }

    /// <summary>Creates a future: the host writes its value, and gives the readable end to a component.</summary>
    /// <param name="elementType">The type of the value, or null.</param>
    /// <param name="readable">The readable end, to give to a component as a value of type <c>future</c>.</param>
    public static ComponentFutureWriter Create(ComponentValueType? elementType, out ComponentValue readable)
    {
        var (reader, writer) = ComponentStreams.NewFuture(elementType, owner: null);
        readable = ComponentValue.FromFutureEnd(reader);
        return new ComponentFutureWriter(writer);
    }

    /// <summary>Writes the value of the future: the reader receives it when it reads the future.</summary>
    /// <param name="value">The value, or null for a future without value type.</param>
    /// <exception cref="InvalidOperationException">The value is already written.</exception>
    public void Write(ComponentValue? value)
    {
        if (_written)
            throw new InvalidOperationException("The value of the future is already written");

        _written = true;
        var buffer = new HostReadableBuffer(_end.ElementType, value is { } some ? [some] : [default]);
        _end.Copy(buffer);
    }
}

/// <summary>The copies of the ends of the host.</summary>
internal static class HostEnds
{
    /// <summary>Starts an operation of the host on an end: an end has one buffer and one event, so it does one copy at a time.</summary>
    /// <param name="isInUse">Whether an operation is in progress, which the caller resets when the operation ends.</param>
    /// <exception cref="InvalidOperationException">An operation is in progress.</exception>
    public static void Start(ref bool isInUse)
    {
        if (isInUse)
            throw new InvalidOperationException("Another operation is in progress on this end of the stream or of the future");

        isInUse = true;
    }

    public static async Task<CopyResult> CopyAsync(StreamOrFutureEnd end, IComponentBuffer buffer, CancellationToken cancellationToken)
    {
        if (end.State == StreamOrFutureEnd.EndState.Done)
            return CopyResult.Dropped;

        end.Copy(buffer);
        if (!end.HasPendingEvent())
        {
            // On the thread of a store, the copy continues on it: the event posts the continuation to the store at once, so
            // that a call that returns after the copy runs it before returning (a continuation that runs asynchronously
            // would reach the store through the thread pool, possibly after the call returned). A second event can replace
            // the first one before the continuation runs.
            TaskCompletionSource completion;
            Action cancel;
            var ended = false;
            void Cancel()
            {
                // The cancellation can come after the end of the copy: the end can be used by another copy
                if (!ended && end.State == StreamOrFutureEnd.EndState.Copying)
                {
                    end.Cancel();
                }
            }

            if (SynchronizationContext.Current is Runtime.ComponentSynchronizationContext store)
            {
                completion = new TaskCompletionSource();
                end.OnPendingEvent = () => store.Post(_ => completion.TrySetResult(), null);

                // The token can be cancelled on any thread, while the thread of the store runs a component that uses the stream
                cancel = () => store.Post(_ => Cancel(), null);
            }
            else
            {
                completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                end.OnPendingEvent = () => completion.TrySetResult();
                cancel = Cancel;
            }

            await using (cancellationToken.Register(cancel).ConfigureAwait(true))
            {
                if (!end.HasPendingEvent())
                {
                    await completion.Task.ConfigureAwait(true);
                }
            }

            ended = true;
            end.OnPendingEvent = null;
        }

        var (_, _, payload) = end.GetPendingEvent();
        return (CopyResult)(payload & 0xF);
    }
}

/// <summary>A buffer of the host that receives the values a component writes.</summary>
internal sealed class HostWritableBuffer(ComponentValueType? elementType, int capacity) : IWritableBuffer
{
    private readonly List<ComponentValue> _received = [];

    public ComponentValueType? ElementType { get; } = elementType;

    public int Progress => _received.Count;

    public int Remain => capacity - _received.Count;

    public IReadOnlyList<ComponentValue> Received => _received;

    public bool HasBytes => false;

    public void Write(ComponentValue[] values) => _received.AddRange(values);

    public void WriteBytes(ReadOnlySpan<byte> bytes, int count) => throw new NotSupportedException();
}

/// <summary>A buffer of the host that receives the bytes a component writes to a <c>stream&lt;u8&gt;</c>.</summary>
internal sealed class HostWritableByteBuffer(ComponentValueType elementType, Memory<byte> destination) : IWritableBuffer
{
    public ComponentValueType? ElementType { get; } = elementType;

    public int Progress { get; private set; }

    public int Remain => destination.Length - Progress;

    public bool HasBytes => true;

    public void Write(ComponentValue[] values)
    {
        var span = destination.Span[Progress..];
        for (var i = 0; i < values.Length; i++)
        {
            span[i] = values[i].AsU8();
        }

        Progress += values.Length;
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes, int count)
    {
        bytes.CopyTo(destination.Span[Progress..]);
        Progress += count;
    }
}

/// <summary>A buffer of the host that holds the values a component reads.</summary>
internal sealed class HostReadableBuffer(ComponentValueType? elementType, ComponentValue[] values) : IReadableBuffer
{
    public ComponentValueType? ElementType { get; } = elementType;

    public int Progress { get; private set; }

    public int Remain => values.Length - Progress;

    public bool HasBytes => false;

    public ReadOnlySpan<byte> ReadBytes(int count) => throw new NotSupportedException();

    public ComponentValue[] Read(int count)
    {
        var result = values.AsSpan(Progress, count).ToArray();
        Progress += count;
        return result;
    }
}

/// <summary>A buffer of the host that holds the bytes a component reads from a <c>stream&lt;u8&gt;</c>.</summary>
internal sealed class HostReadableByteBuffer(ComponentValueType elementType, ReadOnlyMemory<byte> source) : IReadableBuffer
{
    public ComponentValueType? ElementType { get; } = elementType;

    public int Progress { get; private set; }

    public int Remain => source.Length - Progress;

    public bool HasBytes => true;

    public ComponentValue[] Read(int count)
    {
        var bytes = ReadBytes(count);
        var values = new ComponentValue[count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = ComponentValue.FromU8(bytes[i]);
        }

        return values;
    }

    public ReadOnlySpan<byte> ReadBytes(int count)
    {
        var bytes = source.Span.Slice(Progress, count);
        Progress += count;
        return bytes;
    }
}
