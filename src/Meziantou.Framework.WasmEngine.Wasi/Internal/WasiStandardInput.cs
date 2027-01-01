using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// The standard input of a module when it can block, such as a pipe or a console: the stream of the host is read in the
/// background, so that a wait can check the interruption of the store, and that a module can ask whether bytes are
/// available. The bytes that a wait does not receive are kept for the next read.
/// </summary>
/// <remarks>
/// The contexts that have the same stream share its <see cref="WasiStandardInput"/>: the bytes that a context asked for
/// and did not read are for the next one. The stream of the host is not closed.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The host owns its stream, which it can use again")]
internal sealed class WasiStandardInput : Stream
{
    private const int BufferSize = 64 * 1024;

    /// <summary>The number of bytes that the module asks for when it only asks whether bytes are available.</summary>
    private const int PollSize = 4096;

    private static readonly ConditionalWeakTable<Stream, WasiStandardInput> Inputs = [];

    private readonly object _lock = new();
    private readonly Stream _stream;
    private byte[] _buffer = [];
    private int _start;
    private int _count;
    private bool _isReading;
    private bool _isCompleted;
    private ExceptionDispatchInfo? _error;
    private TaskCompletionSource? _changed;

    private WasiStandardInput(Stream stream)
    {
        _stream = stream;
    }

    /// <summary>
    /// Returns the stream that a module reads: the stream itself when its reads do not wait (a stream in memory, a file),
    /// or on the browser, where nothing can wait.
    /// </summary>
    public static Stream? Create(Stream? stream)
    {
        if (stream is null or WasiStandardInput || stream == Null || stream.CanSeek || OperatingSystem.IsBrowser())
            return stream;

        return Inputs.GetValue(stream, static stream => new WasiStandardInput(stream));
    }

    /// <summary>Gives back bytes that a reader took from a stream returned by <see cref="Create"/> and did not use.</summary>
    public static void Unread(Stream stream, ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return;

        if (stream is WasiStandardInput input)
        {
            input.Unread(bytes);
        }
        else if (stream.CanSeek)
        {
            stream.Seek(-bytes.Length, SeekOrigin.Current);
        }
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>The number of bytes that a read returns without waiting.</summary>
    public int AvailableBytes
    {
        get
        {
            lock (_lock)
            {
                return _count;
            }
        }
    }

    /// <summary>Whether a read returns without waiting: bytes are available, or the end of the stream, or an error.</summary>
    public bool IsReady()
    {
        lock (_lock)
        {
            return IsReadyOrStart(PollSize);
        }
    }

    /// <summary>Whether a read returns without waiting. Otherwise, starts to read the stream of the host.</summary>
    private bool IsReadyOrStart(int count)
    {
        if (_count > 0 || _isCompleted || _error is not null)
            return true;

        if (!_isReading)
        {
            // The module receives what it asks for: the bytes that follow stay in the stream of the host
            _isReading = true;
            var size = Math.Clamp(count, 1, BufferSize);
            if (_buffer.Length < size)
            {
                _buffer = new byte[size];
            }

            ThreadPool.UnsafeQueueUserWorkItem(static state => _ = state.Input.FillAsync(state.Buffer, state.Size), (Input: this, Buffer: _buffer, Size: size), preferLocal: false);
        }

        return false;
    }

    private async Task FillAsync(byte[] buffer, int size)
    {
        var read = 0;
        ExceptionDispatchInfo? error = null;
        try
        {
            read = await _stream.ReadAsync(buffer.AsMemory(0, size)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ExceptionDispatchInfo.Capture(ex);
        }

        TaskCompletionSource? changed;
        lock (_lock)
        {
            _isReading = false;
            _error = error;
            _isCompleted = error is null && read == 0;
            if (_count > 0)
            {
                // A reader gave back bytes while the stream was read: they are before the new ones
                var bytes = new byte[_count + read];
                _buffer.AsSpan(_start, _count).CopyTo(bytes);
                buffer.AsSpan(0, read).CopyTo(bytes.AsSpan(_count));
                _buffer = bytes;
                _start = 0;
                _count += read;
            }
            else
            {
                _buffer = buffer;
                _start = 0;
                _count = read;
            }

            changed = _changed;
            _changed = null;
            Monitor.PulseAll(_lock);
        }

        changed?.TrySetResult();
    }

    private void Unread(ReadOnlySpan<byte> unread)
    {
        TaskCompletionSource? changed;
        lock (_lock)
        {
            var bytes = new byte[unread.Length + _count];
            unread.CopyTo(bytes);
            _buffer.AsSpan(_start, _count).CopyTo(bytes.AsSpan(unread.Length));
            _buffer = bytes;
            _start = 0;
            _count = bytes.Length;
            changed = _changed;
            _changed = null;
            Monitor.PulseAll(_lock);
        }

        // Another reader can wait for the bytes
        changed?.TrySetResult();
    }

    /// <summary>Reads the bytes that are available: returns false when a read has to wait. A read of 0 bytes is the end of the stream.</summary>
    public bool TryRead(Span<byte> buffer, out int read) => TryRead(buffer, buffer.Length, out read);

    /// <summary>
    /// Reads the bytes that are available, as <see cref="TryRead(Span{byte}, out int)"/>. When there are none, the stream of
    /// the host is read for <paramref name="requested"/> bytes: the module has other buffers after this one.
    /// </summary>
    public bool TryRead(Span<byte> buffer, int requested, out int read)
    {
        lock (_lock)
        {
            read = 0;
            return buffer.IsEmpty || TryReadCore(buffer, requested, out read);
        }
    }

    /// <summary>Reads the bytes that were already received, without reading the stream of the host: a read of 0 bytes is not the end of the stream.</summary>
    public int ReadReceived(Span<byte> buffer)
    {
        lock (_lock)
        {
            var read = Math.Min(_count, buffer.Length);
            _buffer.AsSpan(_start, read).CopyTo(buffer);
            _start += read;
            _count -= read;
            return read;
        }
    }

    private bool TryReadCore(Span<byte> buffer, int requested, out int read)
    {
        read = 0;
        if (!IsReadyOrStart(requested))
            return false;

        if (_count > 0)
        {
            read = ReadReceived(buffer);
        }
        else if (_error is { } error)
        {
            // One read receives the error, and the next one reads the stream of the host again
            _error = null;
            error.Throw();
        }

        return true;
    }

    /// <summary>Reads bytes, and waits for them: the wait checks the interruption of <paramref name="store"/>. A read of 0 bytes is the end of the stream.</summary>
    /// <exception cref="WasiSleep.InterruptedException">The interruption action of the store stopped the wait: no byte is lost.</exception>
    [UnsupportedOSPlatform("browser")]
    public int Read(Span<byte> buffer, WasmStore? store) => Read(buffer, buffer.Length, store);

    /// <summary>Reads bytes, and waits for them, as <see cref="Read(Span{byte}, WasmStore?)"/>. The stream of the host is read for <paramref name="requested"/> bytes.</summary>
    /// <exception cref="WasiSleep.InterruptedException">The interruption action of the store stopped the wait: no byte is lost.</exception>
    [UnsupportedOSPlatform("browser")]
    public int Read(Span<byte> buffer, int requested, WasmStore? store)
    {
        while (true)
        {
            if (TryRead(buffer, requested, out var read))
                return read;

            WasiSleep.CheckInterrupt(store);
            WaitUntilReady(WasiSleep.InterruptionCheckInterval);
        }
    }

    /// <summary>Waits until a read does not have to wait, at most <paramref name="timeout"/>.</summary>
    [UnsupportedOSPlatform("browser")]
    public void WaitUntilReady(TimeSpan timeout)
    {
        var start = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            while (!IsReadyOrStart(PollSize))
            {
                var remaining = timeout - Stopwatch.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero || !Monitor.Wait(_lock, remaining))
                    return;
            }
        }
    }

    public override int Read(Span<byte> buffer)
    {
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("The standard input cannot block on the browser");

        return Read(buffer, store: null);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                if (buffer.IsEmpty)
                    return 0;

                if (TryReadCore(buffer.Span, buffer.Length, out var read))
                    return read;

                _changed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                changed = _changed.Task;
            }

            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
