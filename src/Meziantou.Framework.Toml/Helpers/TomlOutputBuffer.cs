using System.Buffers;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Toml.Helpers;

// A growable buffer of UTF-8 bytes rented from the pool. The whole buffer is cleared before it is returned: the text removed by
// Clear and Truncate, or written by a call that failed, is after its length.
internal sealed class TomlOutputBuffer : IBufferWriter<byte>, IDisposable
{
    private byte[] _buffer;
    private int _length;

    public TomlOutputBuffer(int initialCapacity = 4096)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
    }

    public int Length => _length;

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _length);

    public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _length);

    public void Clear() => _length = 0;

    public void Truncate(int length) => _length = length;

    public void Advance(int count) => _length += count;

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsMemory(_length);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureCapacity(sizeHint);
        return _buffer.AsSpan(_length);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(byte value)
    {
        if (_length == _buffer.Length)
        {
            Grow(1);
        }

        _buffer[_length++] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ReadOnlySpan<byte> value)
    {
        if (_buffer.Length - _length < value.Length)
        {
            Grow(value.Length);
        }

        value.CopyTo(_buffer.AsSpan(_length));
        _length += value.Length;
    }

    public void Write(byte value, int count)
    {
        EnsureCapacity(count);
        _buffer.AsSpan(_length, count).Fill(value);
        _length += count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureCapacity(int sizeHint)
    {
        if (sizeHint <= 0)
        {
            sizeHint = 1;
        }

        if (_buffer.Length - _length < sizeHint)
        {
            Grow(sizeHint);
        }
    }

    private void Grow(int sizeHint)
    {
        var requiredSize = (long)_length + sizeHint;
        if (requiredSize > Array.MaxLength)
        {
            throw new InvalidOperationException("The pending bytes exceed the maximum length of an array.");
        }

        var newSize = Math.Max((int)requiredSize, (int)Math.Min(Array.MaxLength, (long)_buffer.Length * 2));
        var larger = ArrayPool<byte>.Shared.Rent(newSize);
        _buffer.AsSpan(0, _length).CopyTo(larger);
        TomlBufferPool.Return(_buffer, _buffer.Length);
        _buffer = larger;
    }

    public void Dispose()
    {
        var buffer = _buffer;
        _buffer = [];
        _length = 0;
        if (buffer.Length > 0)
        {
            TomlBufferPool.Return(buffer, buffer.Length);
        }
    }
}
