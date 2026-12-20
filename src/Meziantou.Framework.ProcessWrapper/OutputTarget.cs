using System.Buffers;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

public abstract class OutputTarget
{
    private protected OutputTarget()
    {
    }

    public static OutputTarget ToStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new StreamOutputTarget(stream);
    }

    public static OutputTarget ToStringBuilder(StringBuilder stringBuilder)
    {
        ArgumentNullException.ThrowIfNull(stringBuilder);
        return new StringBuilderOutputTarget(stringBuilder);
    }

    public static OutputTarget ToTextDelegate(Action<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new TextDelegateOutputTarget(handler);
    }

    public static OutputTarget ToTextWriter(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return new TextWriterOutputTarget(writer);
    }

    public static OutputTarget ToBytesDelegate(Action<byte[]> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new BytesDelegateOutputTarget(handler);
    }

    public static OutputTarget ToProcessOutputCollection(ProcessOutputCollection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        return new ProcessOutputCollectionOutputTarget(collection, ProcessOutputType.StandardOutput);
    }

    public static OutputTarget ToProcessPipe(ProcessPipe pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        return new ProcessPipeOutputTarget(pipe);
    }

    public static implicit operator OutputTarget(Stream stream) => ToStream(stream);

    public static implicit operator OutputTarget(StringBuilder stringBuilder) => ToStringBuilder(stringBuilder);

    public static implicit operator OutputTarget(Action<string> handler) => ToTextDelegate(handler);

    public static implicit operator OutputTarget(TextWriter writer) => ToTextWriter(writer);

    public static implicit operator OutputTarget(ProcessOutputCollection collection) => ToProcessOutputCollection(collection);

    public abstract void Write(ReadOnlySpan<byte> write);

    public virtual void NotifyProcessCompleted()
    {
    }

    internal virtual void SetEncoding(Encoding encoding)
    {
    }

    /// <summary>Sets the maximum number of characters of a line that the line targets dispatch, or <see langword="null"/> for no limit.</summary>
    internal virtual void SetMaxLineLength(int? maxLineLength)
    {
    }

    internal virtual OutputTarget ForOutputType(ProcessOutputType outputType) => this;

    /// <summary>
    /// Gets the target that one stream of one execution writes to, and notifies once the stream ends. The same target
    /// can be used by the two streams of a process, and by executions that run at the same time, so a target that keeps
    /// the state of a stream (a decoder, a partial line) returns a new target, which writes to the same sink.
    /// </summary>
    internal virtual OutputTarget OpenForStream(int? maxLineLength) => this;

    /// <summary>Releases what a target opened by <see cref="OpenForStream"/> holds, without writing anything, once its output is abandoned.</summary>
    internal virtual void Release()
    {
    }

    private sealed class StreamOutputTarget(Stream stream) : OutputTarget
    {
        private readonly Stream _stream = SynchronizedWriteStream.Create(stream);

        public override void Write(ReadOnlySpan<byte> write)
        {
            _stream.Write(write);
        }

        public override void NotifyProcessCompleted()
        {
            _stream.Flush();
        }
    }

    private sealed class StringBuilderOutputTarget(StringBuilder stringBuilder) : OutputTarget
    {
        private readonly Lock _syncObject = SharedSinkLock.For(stringBuilder);
        private Decoder _decoder = Encoding.UTF8.GetDecoder();

        public override void Write(ReadOnlySpan<byte> write)
        {
            if (write.IsEmpty)
                return;

            lock (_syncObject)
            {
                // GetCharCount does not consume the bytes, only GetChars does. Returning early when the
                // buffer holds nothing but the start of a multi-byte character would drop those bytes
                // instead of leaving them buffered in the decoder for the next call.
                var charCount = _decoder.GetCharCount(write, flush: false);
                var rentedChars = charCount == 0 ? null : ArrayPool<char>.Shared.Rent(charCount);
                try
                {
                    var charsRead = _decoder.GetChars(write, rentedChars.AsSpan(0, charCount), flush: false);
                    if (charsRead > 0)
                    {
                        stringBuilder.Append(rentedChars.AsSpan(0, charsRead));
                    }
                }
                finally
                {
                    if (rentedChars is not null)
                    {
                        ArrayPool<char>.Shared.Return(rentedChars);
                    }
                }
            }
        }

        internal override OutputTarget OpenForStream(int? maxLineLength) => new StringBuilderOutputTarget(stringBuilder);

        public override void NotifyProcessCompleted()
        {
            lock (_syncObject)
            {
                var charCount = _decoder.GetCharCount(ReadOnlySpan<byte>.Empty, flush: true);
                if (charCount == 0)
                    return;

                var chars = new char[charCount];
                var charsRead = _decoder.GetChars(ReadOnlySpan<byte>.Empty, chars, flush: true);
                stringBuilder.Append(chars, 0, charsRead);
            }
        }

        internal override void SetEncoding(Encoding encoding)
        {
            lock (_syncObject)
            {
                _decoder = encoding.GetDecoder();
            }
        }
    }

    private sealed class TextDelegateOutputTarget(Action<string> handler) : LineBasedTextOutputTarget(handler)
    {
        protected override LineBasedTextOutputTarget CreateForStream() => new TextDelegateOutputTarget(handler);

        protected override void HandleLine(string line)
        {
            handler(line);
        }
    }

    private sealed class TextWriterOutputTarget(TextWriter writer) : LineBasedTextOutputTarget(writer)
    {
        protected override LineBasedTextOutputTarget CreateForStream() => new TextWriterOutputTarget(writer);

        protected override void HandleLine(string line)
        {
            SynchronizedTextWriter.WriteLine(writer, line);
        }
    }

    private sealed class BytesDelegateOutputTarget(Action<byte[]> handler) : OutputTarget
    {
        private readonly Lock _syncObject = SharedSinkLock.For(handler);

        public override void Write(ReadOnlySpan<byte> write)
        {
            var copy = write.ToArray();
            lock (_syncObject)
            {
                handler(copy);
            }
        }
    }

    private sealed class ProcessOutputCollectionOutputTarget(ProcessOutputCollection collection, ProcessOutputType outputType) : LineBasedTextOutputTarget(collection)
    {
        protected override void HandleLine(string line)
        {
            collection.Add(outputType, line);
        }

        internal override OutputTarget ForOutputType(ProcessOutputType targetOutputType)
        {
            return new ProcessOutputCollectionOutputTarget(collection, targetOutputType);
        }

        protected override LineBasedTextOutputTarget CreateForStream() => new ProcessOutputCollectionOutputTarget(collection, outputType);
    }

    private sealed class ProcessPipeOutputTarget(ProcessPipe pipe) : OutputTarget
    {
        public override void Write(ReadOnlySpan<byte> write)
        {
            pipe.Write(write);
        }

        public override void NotifyProcessCompleted()
        {
            pipe.DisposeWriter();
        }

        // Several streams can write to one pipe, as in "2>&1 |": the pipe ends once the last of them ends
        internal override OutputTarget OpenForStream(int? maxLineLength)
        {
            pipe.AcquireWriter();
            return new ProcessPipeStreamOutputTarget(pipe);
        }
    }

    private sealed class ProcessPipeStreamOutputTarget(ProcessPipe pipe) : OutputTarget
    {
        private int _isReleased;

        public override void Write(ReadOnlySpan<byte> write)
        {
            pipe.Write(write);
        }

        public override void NotifyProcessCompleted()
        {
            Release();
        }

        internal override void Release()
        {
            if (Interlocked.Exchange(ref _isReleased, 1) == 0)
            {
                pipe.ReleaseWriter();
            }
        }
    }

    private abstract class LineBasedTextOutputTarget(object sink) : OutputTarget
    {
        private readonly Lock _syncObject = SharedSinkLock.For(sink);
        private Decoder _decoder = Encoding.UTF8.GetDecoder();
        private readonly StringBuilder _lineBuilder = new();
        private bool _lastCharacterWasCarriageReturn;
        private int _maxLineLength = int.MaxValue;

        public override void Write(ReadOnlySpan<byte> write)
        {
            if (write.IsEmpty)
                return;

            lock (_syncObject)
            {
                // GetCharCount does not consume the bytes, only GetChars does. Returning early when the
                // buffer holds nothing but the start of a multi-byte character would drop those bytes
                // instead of leaving them buffered in the decoder for the next call.
                var charCount = _decoder.GetCharCount(write, flush: false);
                var rentedChars = charCount == 0 ? null : ArrayPool<char>.Shared.Rent(charCount);
                try
                {
                    var charsRead = _decoder.GetChars(write, rentedChars.AsSpan(0, charCount), flush: false);
                    if (charsRead > 0)
                    {
                        DispatchLines(rentedChars.AsSpan(0, charsRead));
                    }
                }
                finally
                {
                    if (rentedChars is not null)
                    {
                        ArrayPool<char>.Shared.Return(rentedChars);
                    }
                }
            }
        }

        public override void NotifyProcessCompleted()
        {
            lock (_syncObject)
            {
                var charCount = _decoder.GetCharCount(ReadOnlySpan<byte>.Empty, flush: true);
                if (charCount > 0)
                {
                    var chars = new char[charCount];
                    var charsRead = _decoder.GetChars(ReadOnlySpan<byte>.Empty, chars, flush: true);
                    DispatchLines(chars.AsSpan(0, charsRead));
                }

                // The line ended by the carriage return is already dispatched
                _lastCharacterWasCarriageReturn = false;
                if (_lineBuilder.Length > 0)
                {
                    DispatchLine([]);
                }
            }
        }

        internal override void SetEncoding(Encoding encoding)
        {
            lock (_syncObject)
            {
                _decoder = encoding.GetDecoder();
                _lineBuilder.Clear();
                _lastCharacterWasCarriageReturn = false;
            }
        }

        internal override void SetMaxLineLength(int? maxLineLength)
        {
            lock (_syncObject)
            {
                // Like the encoding, the limit is set before the process starts. Starting a new line keeps the buffered
                // line no longer than the limit, which AppendToLine relies on.
                _maxLineLength = maxLineLength ?? int.MaxValue;
                _lineBuilder.Clear();
                _lastCharacterWasCarriageReturn = false;
            }
        }

        protected abstract void HandleLine(string line);

        protected abstract LineBasedTextOutputTarget CreateForStream();

        internal sealed override OutputTarget OpenForStream(int? maxLineLength)
        {
            var target = CreateForStream();
            target.SetMaxLineLength(maxLineLength);
            return target;
        }

        private void DispatchLines(ReadOnlySpan<char> chars)
        {
            while (!chars.IsEmpty)
            {
                // A handler can write to this target while it handles a line, so the pending carriage
                // return is checked after each line, not only at the start of the chunk.
                if (_lastCharacterWasCarriageReturn)
                {
                    _lastCharacterWasCarriageReturn = false;
                    if (chars[0] == '\n')
                    {
                        chars = chars[1..];
                        continue;
                    }
                }

                var index = chars.IndexOfAny('\r', '\n');
                if (index < 0)
                {
                    AppendToLine(chars);
                    return;
                }

                var isCarriageReturn = chars[index] == '\r';
                DispatchLine(chars[..index]);
                if (isCarriageReturn)
                {
                    _lastCharacterWasCarriageReturn = true;
                }

                chars = chars[(index + 1)..];
            }
        }

        private void DispatchLine(ReadOnlySpan<char> lineEnd)
        {
            if (_lineBuilder.Length == 0 && lineEnd.Length <= _maxLineLength)
            {
                HandleLine(new string(lineEnd));
                return;
            }

            AppendToLine(lineEnd);
            DispatchBufferedLine();
        }

        // A process can write any amount of text without a line break. Without a limit, the line is buffered until the
        // next line break or the end of the output. With a limit, the first characters of a longer line are dispatched
        // as a line as soon as the line exceeds the limit, so the buffer never holds more than the limit.
        private void AppendToLine(ReadOnlySpan<char> chars)
        {
            // The buffered line is never longer than the limit. Compare without adding the lengths, which can overflow
            // when there is no limit.
            while (chars.Length > _maxLineLength - _lineBuilder.Length)
            {
                var count = _maxLineLength - _lineBuilder.Length;

                // Keep the two halves of a surrogate pair on the same line, unless a line cannot hold them both
                if (_maxLineLength > 1 && char.IsLowSurrogate(chars[count]) && char.IsHighSurrogate(count > 0 ? chars[count - 1] : _lineBuilder[^1]))
                {
                    if (count == 0)
                    {
                        var highSurrogate = _lineBuilder[^1];
                        _lineBuilder.Length--;
                        DispatchBufferedLine();
                        _lineBuilder.Append(highSurrogate);
                        continue;
                    }

                    count--;
                }

                _lineBuilder.Append(chars[..count]);
                chars = chars[count..];
                DispatchBufferedLine();
            }

            _lineBuilder.Append(chars);
        }

        private void DispatchBufferedLine()
        {
            // The builder is cleared before the handler runs: the handler can write to this target
            var line = _lineBuilder.ToString();
            _lineBuilder.Clear();
            HandleLine(line);
        }
    }

    // The same sink can be attached to both standard output and standard error, and to executions that
    // run at the same time, and the stream pumps run concurrently. Each stream writes through its own
    // target (see OpenForStream), and targets built from one sink share a single lock so the sink is
    // never mutated from two threads at once, matching what SynchronizedWriteStream and
    // SynchronizedTextWriter already do for streams and text writers.
    private static class SharedSinkLock
    {
        private static readonly ConditionalWeakTable<object, Lock> LockBySink = new();

        public static Lock For(object sink) => LockBySink.GetValue(sink, static _ => new Lock());
    }

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The wrapped stream and semaphore are shared and owned by the caller/ConditionalWeakTable.")]
    private sealed class SynchronizedWriteStream : Stream
    {
        private static readonly ConditionalWeakTable<Stream, SemaphoreSlim> SemaphoreByStream = new();

        private readonly Stream _stream;
        private readonly SemaphoreSlim _semaphore;

        private SynchronizedWriteStream(Stream stream)
        {
            _stream = stream;
            _semaphore = SemaphoreByStream.GetValue(stream, static _ => new SemaphoreSlim(1, 1));
        }

        public override bool CanRead => _stream.CanRead;

        public override bool CanSeek => _stream.CanSeek;

        public override bool CanWrite => _stream.CanWrite;

        public override long Length => _stream.Length;

        public override long Position
        {
            get => _stream.Position;
            set => _stream.Position = value;
        }

        public static Stream Create(Stream stream)
        {
            if (stream is SynchronizedWriteStream)
                return stream;

            return new SynchronizedWriteStream(stream);
        }

        public override void Flush()
        {
            _semaphore.Wait();
            try
            {
                _stream.Flush();
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return FlushAsyncCore(cancellationToken);
        }

        private async Task FlushAsyncCore(CancellationToken cancellationToken)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => _stream.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => _stream.Seek(offset, origin);

        public override void SetLength(long value) => _stream.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count)
        {
            _semaphore.Wait();
            try
            {
                _stream.Write(buffer, offset, count);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _semaphore.Wait();
            try
            {
                _stream.Write(buffer);
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return WriteAsyncCore(buffer, cancellationToken);
        }

        private async ValueTask WriteAsyncCore(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _stream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _semaphore.Release();
            }
        }
    }

    private static class SynchronizedTextWriter
    {
        private static readonly ConditionalWeakTable<TextWriter, SemaphoreSlim> SemaphoreByWriter = new();

        public static void WriteLine(TextWriter writer, string line)
        {
            var semaphore = SemaphoreByWriter.GetValue(writer, static _ => new SemaphoreSlim(1, 1));
            semaphore.Wait();
            try
            {
                writer.WriteLine(line);
            }
            finally
            {
                semaphore.Release();
            }
        }
    }
}
