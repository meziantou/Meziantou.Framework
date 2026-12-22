using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.Ppmd;

/// <summary>Reads the bytes of a stream through a buffer.</summary>
internal sealed class PpmdStreamByteSource : PpmdByteSource
{
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The decoder stream owns the stream")]
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[16384];
    private int _position;
    private int _length;
    private bool _endOfStream;

    public PpmdStreamByteSource(Stream stream)
    {
        _stream = stream;
    }

    /// <summary>Gets the number of bytes that <see cref="ReadByte"/> returns without reading the stream.</summary>
    public int Available => _length - _position;

    /// <summary>Gets a value indicating whether the stream has no more data: only the available bytes remain.</summary>
    public bool IsEndOfStream => _endOfStream;

    /// <summary>Reads the stream once, and keeps the available bytes, which must not fill the buffer.</summary>
    public async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        _buffer.AsSpan(_position, Available).CopyTo(_buffer);
        _length -= _position;
        _position = 0;
        var read = await _stream.ReadAsync(_buffer.AsMemory(_length), cancellationToken).ConfigureAwait(false);
        if (read <= 0)
        {
            _endOfStream = true;
        }
        else
        {
            _length += read;
        }
    }

    public override int ReadByte()
    {
        if (_position < _length)
            return _buffer[_position++];

        return ReadByteSlow();
    }

    /// <summary>Gets a value indicating whether <paramref name="count"/> bytes can be read without reading the stream, because they are in the buffer or because the stream ended.</summary>
    public bool HasInput(int count) => _length - _position >= count || _endOfStream;

    /// <summary>Reads the stream asynchronously until <see cref="HasInput"/> returns <see langword="true"/> for <paramref name="count"/> bytes (at most the size of the buffer).</summary>
    public async ValueTask FillAsync(int count, CancellationToken cancellationToken)
    {
        while (!HasInput(count))
        {
            _buffer.AsSpan(_position, _length - _position).CopyTo(_buffer);
            _length -= _position;
            _position = 0;
            var read = await _stream.ReadAsync(_buffer.AsMemory(_length), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                _endOfStream = true;
            }
            else
            {
                _length += read;
            }
        }
    }

    private int ReadByteSlow()
    {
        if (_endOfStream)
            return -1;

        _length = _stream.Read(_buffer, 0, _buffer.Length);
        if (_length <= 0)
        {
            _length = 0;
            _position = 0;
            _endOfStream = true;
            return -1;
        }

        _position = 1;
        return _buffer[0];
    }
}
