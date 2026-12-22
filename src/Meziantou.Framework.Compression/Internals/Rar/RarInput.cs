using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// A buffered, forward reader of a volume of a RAR archive that tracks its position. On a seekable stream, skipping
/// seeks; otherwise it reads and discards. The headers are parsed from the buffer: <see cref="Fill"/> or
/// <see cref="FillAsync"/> buffers a whole header, and the same code parses it.
/// </summary>
internal sealed class RarInput
{
    private const int MaxReadSize = 64 * 1024;

    // The headers are small, and a seek usually moves to the next one, after the data of an entry
    private const int MinReadSize = 4 * 1024;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The input does not own the stream")]
    private readonly Stream _stream;
    private readonly bool _seekable;
    private byte[] _buffer;
    private int _offset;
    private int _length;
    private long _bufferPosition;
    private bool _endOfStream;

    // The size of the next read of the stream: it doubles while the stream is read sequentially
    private int _readSize;

    public RarInput(Stream stream)
    {
        _stream = stream;
        _seekable = stream.CanSeek;
        _bufferPosition = _seekable ? stream.Position : 0;
        _readSize = _seekable ? MinReadSize : MaxReadSize;
        _buffer = new byte[_readSize];
    }

    /// <summary>Gets the position of the next byte in the stream (relative to the position of the stream when the input was created, on a non-seekable stream).</summary>
    public long Position => _bufferPosition + _offset;

    /// <summary>Gets the bytes that are read from the stream and not consumed yet.</summary>
    public ReadOnlySpan<byte> Buffered => _buffer.AsSpan(_offset, _length - _offset);

    /// <summary>Consumes <paramref name="count"/> bytes of <see cref="Buffered"/>.</summary>
    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _length - _offset);
        _offset += count;
    }

    /// <summary>Reads the stream until <see cref="Buffered"/> has at least <paramref name="count"/> bytes; returns <see langword="false"/> when the stream ends first.</summary>
    public bool Fill(int count)
    {
        while (_length - _offset < count)
        {
            if (_endOfStream)
                return false;

            Complete(_stream.Read(PrepareRead().Span));
        }

        return true;
    }

    /// <summary>Reads the stream until <see cref="Buffered"/> has at least <paramref name="count"/> bytes; returns <see langword="false"/> when the stream ends first.</summary>
    public async ValueTask<bool> FillAsync(int count, CancellationToken cancellationToken)
    {
        while (_length - _offset < count)
        {
            if (_endOfStream)
                return false;

            Complete(await _stream.ReadAsync(PrepareRead(), cancellationToken).ConfigureAwait(false));
        }

        return true;
    }

    /// <summary>Reads the next bytes; returns 0 only at the end of the stream, or when <paramref name="buffer"/> is empty.</summary>
    public int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;

        if (IsDirectRead(buffer.Length))
        {
            PrepareDirectRead();
            return CompleteDirectRead(_stream.Read(buffer));
        }

        return Fill(1) ? ReadBuffered(buffer) : 0;
    }

    /// <summary>Reads the next bytes; returns 0 only at the end of the stream, or when <paramref name="buffer"/> is empty.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty)
            return 0;

        if (IsDirectRead(buffer.Length))
        {
            PrepareDirectRead();
            return CompleteDirectRead(await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));
        }

        return await FillAsync(1, cancellationToken).ConfigureAwait(false) ? ReadBuffered(buffer.Span) : 0;
    }

    /// <summary>Skips <paramref name="count"/> bytes; returns <see langword="false"/> when the stream ends first.</summary>
    public bool Skip(long count)
    {
        while (!TrySkip(ref count))
        {
            if (!Fill(1))
                return false;
        }

        return true;
    }

    /// <summary>Skips <paramref name="count"/> bytes; returns <see langword="false"/> when the stream ends first.</summary>
    public async ValueTask<bool> SkipAsync(long count, CancellationToken cancellationToken)
    {
        while (!TrySkip(ref count))
        {
            if (!await FillAsync(1, cancellationToken).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Finds the signature of a RAR archive in the first <paramref name="maxOffset"/> bytes (the size of the largest SFX
    /// module), and positions the input after it.
    /// </summary>
    /// <returns>The format of the archive, or <see langword="null"/> when there is no signature.</returns>
    public RarFormatVersion? FindSignature(long maxOffset)
    {
        var search = new SignatureSearch(maxOffset);
        while (!TryFindSignature(ref search))
        {
            Fill(search.Required);
        }

        return search.Format;
    }

    /// <summary>
    /// Finds the signature of a RAR archive in the first <paramref name="maxOffset"/> bytes (the size of the largest SFX
    /// module), and positions the input after it.
    /// </summary>
    /// <returns>The format of the archive, or <see langword="null"/> when there is no signature.</returns>
    public async ValueTask<RarFormatVersion?> FindSignatureAsync(long maxOffset, CancellationToken cancellationToken)
    {
        var search = new SignatureSearch(maxOffset);
        while (!TryFindSignature(ref search))
        {
            await FillAsync(search.Required, cancellationToken).ConfigureAwait(false);
        }

        return search.Format;
    }

    /// <summary>Searches the signature in the buffered bytes; returns <see langword="false"/> when <see cref="SignatureSearch.Required"/> bytes must be buffered (or the end of the stream reached) to continue.</summary>
    private bool TryFindSignature(ref SignatureSearch search)
    {
        ReadOnlySpan<byte> prefix = "Rar!\u001A\u0007"u8;
        while (search.Scanned <= search.MaxOffset)
        {
            var span = Buffered;
            var index = span.IndexOf(prefix);
            if (index < 0)
            {
                // Keep the last bytes: a signature may cross the end of the buffer
                var consumed = Math.Max(0, span.Length - (prefix.Length - 1));
                Consume(ref search, consumed);
                if (_endOfStream)
                    return true;

                search.Required = span.Length - consumed + 1;
                return false;
            }

            if (index + 7 <= span.Length && span[index + 6] is 0)
            {
                Advance(index + 7);
                search.Format = RarFormatVersion.Rar4;
                return true;
            }

            if (index + 8 <= span.Length)
            {
                if (span[index + 6] is 1 && span[index + 7] is 0)
                {
                    Advance(index + 8);
                    search.Format = RarFormatVersion.Rar5;
                    return true;
                }

                // Not a signature: continue after it
                Consume(ref search, index + 1);
                continue;
            }

            Consume(ref search, index);
            if (_endOfStream)
                return true;

            search.Required = span.Length - index + 1;
            return false;
        }

        return true;

        void Consume(ref SignatureSearch search, int count)
        {
            Advance(count);
            search.Scanned += count;
        }
    }

    /// <summary>Skips what can be skipped without reading the stream; returns <see langword="false"/> when the stream must be read to skip the rest.</summary>
    private bool TrySkip(ref long count)
    {
        var buffered = _length - _offset;
        if (count <= buffered)
        {
            _offset += (int)count;
            return true;
        }

        count -= buffered;
        _offset = _length;
        if (!_seekable)
            return false;

        // The next bytes are read with the ones that follow when they are close, instead of one read per small entry
        _readSize = count <= _readSize ? Math.Min(_readSize * 2, MaxReadSize) : MinReadSize;
        var target = _bufferPosition + _length + count;
        _bufferPosition = target;
        _offset = 0;
        _length = 0;
        _endOfStream = target > _stream.Length;
        count = 0;
        return !_endOfStream;
    }

    private bool IsDirectRead(int count) => _offset == _length && count >= MaxReadSize && !_endOfStream;

    private void PrepareDirectRead()
    {
        _bufferPosition += _length;
        _offset = 0;
        _length = 0;
        SeekToEndOfBuffer();
    }

    private int CompleteDirectRead(int read)
    {
        _bufferPosition += read;
        _endOfStream = read is 0;
        return read;
    }

    private int ReadBuffered(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, _length - _offset);
        _buffer.AsSpan(_offset, count).CopyTo(buffer);
        _offset += count;
        return count;
    }

    /// <summary>Gets the part of the buffer to read the stream to, after the buffered bytes.</summary>
    private Memory<byte> PrepareRead()
    {
        var available = _length - _offset;
        if (_offset > 0)
        {
            _buffer.AsSpan(_offset, available).CopyTo(_buffer);
            _bufferPosition += _offset;
            _offset = 0;
            _length = available;
        }

        // The buffer grows with the bytes that are read, not with the size a header declares. A stream may return a few bytes
        // per read: use the free space first, so that the buffer is not copied for each read
        if (_buffer.Length < _readSize || _buffer.Length - available < MinReadSize)
        {
            Array.Resize(ref _buffer, Math.Max(available + _readSize, (int)Math.Min(Array.MaxLength, available * 2L)));
        }

        SeekToEndOfBuffer();
        return _buffer.AsMemory(_length, Math.Min(_readSize, _buffer.Length - _length));
    }

    private void Complete(int read)
    {
        if (read is 0)
        {
            _endOfStream = true;
            return;
        }

        _length += read;
        _readSize = Math.Min(_readSize * 2, MaxReadSize);
    }

    private void SeekToEndOfBuffer()
    {
        // The entries of a random-access archive read the stream at other positions
        if (_seekable)
        {
            var position = _bufferPosition + _length;
            if (_stream.Position != position)
            {
                _stream.Position = position;
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private struct SignatureSearch(long maxOffset)
    {
        public long MaxOffset { get; } = maxOffset;

        public long Scanned { get; set; }

        /// <summary>Gets or sets the number of bytes to buffer to continue the search.</summary>
        public int Required { get; set; }

        public RarFormatVersion? Format { get; set; }
    }
}
