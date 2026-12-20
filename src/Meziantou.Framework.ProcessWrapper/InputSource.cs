using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

public abstract class InputSource
{
    private protected InputSource()
    {
    }

    /// <summary>Creates a source that reads a <see cref="Stream"/>.</summary>
    /// <param name="stream">The stream. It is read while the process consumes its input, so it must not be disposed before the process completes. The source does not dispose it.</param>
    /// <remarks>The stream is read only once: the first execution consumes it, and the next executions get what remains, usually nothing. Executions that run at the same time cannot share it: starting a second one throws an <see cref="InvalidOperationException"/>.</remarks>
    public static InputSource FromStream(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return new StreamInputSource(stream);
    }

    /// <summary>Creates a source that encodes a string in UTF-8.</summary>
    /// <param name="text">The text.</param>
    /// <remarks>Each execution of a process reads the whole text, including executions that run at the same time.</remarks>
    public static InputSource FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new BytesInputSource(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>Creates a source that reads a copy of the bytes.</summary>
    /// <param name="bytes">The bytes.</param>
    /// <remarks>Each execution of a process reads all the bytes, including executions that run at the same time.</remarks>
    public static InputSource FromBytes(ReadOnlyMemory<byte> bytes)
    {
        return new BytesInputSource(bytes.ToArray());
    }

    /// <summary>Creates a source that reads a <see cref="TextReader"/> and encodes its content in UTF-8.</summary>
    /// <param name="reader">The reader. It is read while the process consumes its input, so it must not be disposed before the process completes. The source does not dispose it.</param>
    /// <remarks>The reader is read only once: the first execution consumes it, and the next executions get what remains, usually nothing. Executions that run at the same time cannot share it: starting a second one throws an <see cref="InvalidOperationException"/>.</remarks>
    public static InputSource FromTextReader(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new TextReaderInputSource(reader);
    }

    /// <summary>Creates a source that reads a file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <remarks>Each execution of a process opens the file, and reads its content at that time, including executions that run at the same time.</remarks>
    public static InputSource FromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new FileInputSource(path);
    }

    /// <summary>Creates a source that reads the output written to a <see cref="ProcessPipe"/>.</summary>
    /// <param name="processPipe">The pipe.</param>
    /// <remarks>The pipe is read only once, by a single execution.</remarks>
    public static InputSource FromProcessPipe(ProcessPipe processPipe)
    {
        ArgumentNullException.ThrowIfNull(processPipe);
        return new ProcessPipeInputSource(processPipe);
    }

    public static implicit operator InputSource(Stream stream) => FromStream(stream);

    public static implicit operator InputSource(string text) => FromText(text);

    public static implicit operator InputSource(byte[] bytes) => FromBytes(bytes);

    public static implicit operator InputSource(ReadOnlyMemory<byte> bytes) => FromBytes(bytes);

    public static implicit operator InputSource(TextReader reader) => FromTextReader(reader);

    public abstract int Read(byte[] buffer);

    /// <summary>Reads the next bytes of the input without blocking the calling thread when the source can be read asynchronously, which is the case of streams, text readers, files and <see cref="ProcessPipe"/>.</summary>
    /// <param name="buffer">The buffer to fill.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of bytes read, or 0 at the end of the input.</returns>
    public abstract ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the source that one execution of a process reads. A source that can be read again, such as a text or a file,
    /// returns a new reader, so every execution, and every clone of a <see cref="ProcessWrapper"/>, sends the whole input.
    /// A source that can be read only once, such as a stream, returns itself.
    /// </summary>
    /// <remarks>Each call is followed by a call to <see cref="NotifyProcessCompleted"/> on the returned source, once the execution no longer reads it.</remarks>
    internal virtual InputSource OpenForExecution()
    {
        return this;
    }

    internal virtual void NotifyProcessCompleted()
    {
    }

    /// <summary>
    /// A source that can be read only once. Executions that run at the same time would split its content
    /// between them at random, and corrupt the state of the reader, so the second one is rejected. The flag
    /// belongs to the stream or the reader, so sources created separately from the same one share it. Stream.Null and
    /// TextReader.Null have no content and no state, so executions can share them.
    /// </summary>
    private abstract class ReadOnceInputSource(object resource) : InputSource
    {
        private static readonly ConditionalWeakTable<object, StrongBox<int>> InUseByResource = new();

        private readonly StrongBox<int>? _isInUse = ReferenceEquals(resource, Stream.Null) || ReferenceEquals(resource, TextReader.Null) || ReferenceEquals(resource, StreamReader.Null)
            ? null
            : InUseByResource.GetValue(resource, static _ => new StrongBox<int>());

        internal sealed override InputSource OpenForExecution()
        {
            if (_isInUse is not null && Interlocked.Exchange(ref _isInUse.Value, 1) != 0)
                throw new InvalidOperationException("The input source is already read by an execution that is running. A source created from a Stream or a TextReader can be read only once, so executions that run at the same time cannot share it: call WithInputStream with a new source before each execution.");

            return this;
        }

        internal sealed override void NotifyProcessCompleted()
        {
            if (_isInUse is not null)
            {
                Volatile.Write(ref _isInUse.Value, 0);
            }
        }
    }

    private sealed class StreamInputSource(Stream stream) : ReadOnceInputSource(stream)
    {
        public override int Read(byte[] buffer)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return stream.Read(buffer, 0, buffer.Length);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return stream.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class BytesInputSource(byte[] bytes) : InputSource
    {
        private int _position;

        public override int Read(byte[] buffer)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return ReadCore(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(ReadCore(buffer.Span));
        }

        // The bytes are never modified, so the readers share them
        internal override InputSource OpenForExecution()
        {
            return new BytesInputSource(bytes);
        }

        private int ReadCore(Span<byte> buffer)
        {
            if (_position >= bytes.Length || buffer.Length == 0)
                return 0;

            var count = Math.Min(buffer.Length, bytes.Length - _position);
            bytes.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }
    }

    private sealed class TextReaderInputSource(TextReader reader) : ReadOnceInputSource(reader)
    {
        private const int CharBufferLength = 2048;

        private readonly Encoder _encoder = Encoding.UTF8.GetEncoder();
        private readonly char[] _chars = new char[CharBufferLength];
        private readonly byte[] _bytes = new byte[Encoding.UTF8.GetMaxByteCount(CharBufferLength)];
        private ReadOnlyMemory<byte> _pendingBytes;
        private bool _isEndOfText;

        public override int Read(byte[] buffer)
        {
            ArgumentNullException.ThrowIfNull(buffer);

            while (buffer.Length > 0 && _pendingBytes.IsEmpty && !_isEndOfText)
            {
                EncodeChars(reader.Read(_chars, 0, _chars.Length));
            }

            return ReadPendingBytes(buffer);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            while (buffer.Length > 0 && _pendingBytes.IsEmpty && !_isEndOfText)
            {
                EncodeChars(await reader.ReadAsync(_chars.AsMemory(), cancellationToken).ConfigureAwait(false));
            }

            return ReadPendingBytes(buffer.Span);
        }

        // A read can end between the two halves of a surrogate pair. The encoder keeps the first half, so
        // encoding the characters may produce no bytes before the end of the text.
        private void EncodeChars(int charCount)
        {
            _isEndOfText = charCount <= 0;
            var byteCount = _encoder.GetBytes(_chars.AsSpan(0, charCount), _bytes, flush: _isEndOfText);
            _pendingBytes = _bytes.AsMemory(0, byteCount);
        }

        private int ReadPendingBytes(Span<byte> buffer)
        {
            var count = Math.Min(buffer.Length, _pendingBytes.Length);
            _pendingBytes.Span[..count].CopyTo(buffer);
            _pendingBytes = _pendingBytes[count..];
            return count;
        }
    }

    private sealed class FileInputSource(string path) : InputSource
    {
        private FileStream? _stream;

        public override int Read(byte[] buffer)
        {
            ArgumentNullException.ThrowIfNull(buffer);

            _stream ??= File.OpenRead(path);
            var bytesRead = _stream.Read(buffer, 0, buffer.Length);
            if (bytesRead == 0)
            {
                _stream.Dispose();
                _stream = null;
            }

            return bytesRead;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _stream ??= new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true);
            var bytesRead = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                await _stream.DisposeAsync().ConfigureAwait(false);
                _stream = null;
            }

            return bytesRead;
        }

        internal override InputSource OpenForExecution()
        {
            return new FileInputSource(path);
        }

        internal override void NotifyProcessCompleted()
        {
            _stream?.Dispose();
            _stream = null;
        }
    }

    private sealed class ProcessPipeInputSource(ProcessPipe processPipe) : InputSource
    {
        public override int Read(byte[] buffer)
        {
            return processPipe.Read(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return processPipe.ReadAsync(buffer, cancellationToken);
        }

        internal override void NotifyProcessCompleted()
        {
            processPipe.DisposeReader();
        }
    }
}
