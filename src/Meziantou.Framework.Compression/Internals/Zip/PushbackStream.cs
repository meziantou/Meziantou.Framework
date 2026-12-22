using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// A buffered forward-only stream whose reader can look at the next bytes before it consumes them (<see cref="FillAsync"/>,
/// <see cref="Buffered"/>, <see cref="Advance"/>), and give back the bytes it read too far (a decoder that reads past the end
/// of its data): they are read again by the next reads. <see cref="Position"/> counts the bytes consumed.
/// </summary>
internal sealed class PushbackStream : ReadOnlyStreamBase
{
    private const int BufferLength = 64 * 1024;

    // The input is read after this offset of the buffer: the bytes that a decoder kept from the previous content of the buffer
    // can be given back without a larger buffer
    private const int Headroom = 64;

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The owner of the stream disposes the input")]
    private readonly Stream _input;
    private byte[] _buffer = new byte[Headroom + BufferLength];
    private int _offset = Headroom;
    private int _count;
    private long _position;

    public PushbackStream(Stream input)
    {
        _input = input;
    }

    /// <summary>Gets the number of bytes consumed: the bytes read minus the bytes given back.</summary>
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    /// <summary>Gets the next bytes, which are in the buffer.</summary>
    public ReadOnlySpan<byte> Buffered => _buffer.AsSpan(_offset, _count);

    /// <summary>Gets a value indicating whether the input ended: <see cref="Buffered"/> has all the remaining bytes.</summary>
    public bool IsEndOfInput { get; private set; }

    /// <summary>Reads the input until <see cref="Buffered"/> has at least <paramref name="minimum"/> bytes, or until its end.</summary>
    /// <returns>The number of bytes of <see cref="Buffered"/>: fewer than <paramref name="minimum"/> only at the end of the input.</returns>
    public ValueTask<int> FillAsync(bool async, int minimum, CancellationToken cancellationToken)
    {
        if (_count >= minimum || IsEndOfInput)
            return new(_count);

        return async ? FillAsyncCore(minimum, cancellationToken) : new(Fill(minimum));
    }

    /// <summary>Reads the input until <see cref="Buffered"/> has at least <paramref name="minimum"/> bytes, or until its end.</summary>
    /// <returns>The number of bytes of <see cref="Buffered"/>: fewer than <paramref name="minimum"/> only at the end of the input.</returns>
    public int Fill(int minimum)
    {
        while (_count < minimum && !IsEndOfInput)
        {
            AddRead(_input.Read(GetFreeSpace(minimum).Span));
        }

        return _count;
    }

    /// <summary>Consumes bytes of <see cref="Buffered"/>.</summary>
    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, _count);
        _offset += count;
        _count -= count;
        _position += count;
    }

    /// <summary>Gives back bytes: the next reads return them first.</summary>
    public void Unread(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        if (data.Length <= _offset)
        {
            _offset -= data.Length;
        }
        else
        {
            var buffer = new byte[Headroom + Math.Max(BufferLength, data.Length + _count)];
            _buffer.AsSpan(_offset, _count).CopyTo(buffer.AsSpan(Headroom + data.Length));
            _buffer = buffer;
            _offset = Headroom;
        }

        data.CopyTo(_buffer.AsSpan(_offset));
        _count += data.Length;
        _position -= data.Length;
    }

    protected override int ReadCore(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;

        if (_count is 0 && !IsEndOfInput)
        {
            // A large read bypasses the buffer
            if (buffer.Length >= BufferLength)
            {
                var direct = _input.Read(buffer);
                _position += direct;
                return direct;
            }

            AddRead(_input.Read(GetFreeSpace(1).Span));
        }

        return ReadBuffered(buffer);
    }

    protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.IsEmpty)
            return 0;

        if (_count is 0 && !IsEndOfInput)
        {
            // A large read bypasses the buffer
            if (buffer.Length >= BufferLength)
            {
                var direct = await _input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                _position += direct;
                return direct;
            }

            AddRead(await _input.ReadAsync(GetFreeSpace(1), cancellationToken).ConfigureAwait(false));
        }

        return ReadBuffered(buffer.Span);
    }

    private async ValueTask<int> FillAsyncCore(int minimum, CancellationToken cancellationToken)
    {
        while (_count < minimum && !IsEndOfInput)
        {
            AddRead(await _input.ReadAsync(GetFreeSpace(minimum), cancellationToken).ConfigureAwait(false));
        }

        return _count;
    }

    private int ReadBuffered(Span<byte> buffer)
    {
        var length = Math.Min(_count, buffer.Length);
        _buffer.AsSpan(_offset, length).CopyTo(buffer);
        Advance(length);
        return length;
    }

    /// <summary>Gets the part of the buffer that follows the buffered bytes, once they are moved to its start.</summary>
    private Memory<byte> GetFreeSpace(int minimum)
    {
        var source = _buffer.AsSpan(_offset, _count);
        if (Headroom + minimum > _buffer.Length)
        {
            _buffer = new byte[Headroom + minimum];
        }

        source.CopyTo(_buffer.AsSpan(Headroom));
        _offset = Headroom;
        return _buffer.AsMemory(Headroom + _count);
    }

    private void AddRead(int read)
    {
        if (read is 0)
        {
            IsEndOfInput = true;
        }

        _count += read;
    }
}
