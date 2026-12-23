using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.HumanReadable.Utils;

/// <summary>
/// A growable buffer of characters whose storage comes from <see cref="ArrayPool{T}.Shared"/>. A <see cref="StringBuilder"/>
/// allocates its chunks and then copies them into the final string, so the output is allocated twice.
/// </summary>
/// <remarks>
/// The array goes back to the pool only when <see cref="Return"/> is called. A buffer that is never returned is collected
/// like any other array, which the pool allows.
/// </remarks>
internal struct PooledCharBuffer
{
    private const int InitialCapacity = 256;

    private char[] _buffer;
    private int _length;

    public PooledCharBuffer()
    {
        _buffer = [];
    }

    public PooledCharBuffer(int initialCapacity)
    {
        _buffer = initialCapacity > 0 ? ArrayPool<char>.Shared.Rent(initialCapacity) : [];
    }

    public readonly int Length => _length;

    public readonly ReadOnlySpan<char> WrittenSpan => _buffer.AsSpan(0, _length);

    public void Truncate(int length)
    {
        Debug.Assert(length >= 0 && length <= _length);
        _length = length;
    }

    public void Append(char value)
    {
        var buffer = _buffer;
        var length = _length;
        if ((uint)length < (uint)buffer.Length)
        {
            buffer[length] = value;
            _length = length + 1;
        }
        else
        {
            AppendWithGrow(value);
        }
    }

    public void Append(char value, int repeatCount)
    {
        if (repeatCount <= 0)
            return;

        EnsureCapacity(repeatCount);
        _buffer.AsSpan(_length, repeatCount).Fill(value);
        _length += repeatCount;
    }

    public void Append(string? value)
    {
        // The new line and the separators are a single character
        if (value is { Length: 1 })
        {
            Append(value[0]);
        }
        else if (value is not null)
        {
            Append(value.AsSpan());
        }
    }

    public void Append(ReadOnlySpan<char> value)
    {
        // Most appends are a few characters (a property name, a separator, a number), so the common case avoids the call to Grow
        var length = _length;
        var buffer = _buffer;
        if ((uint)value.Length <= (uint)(buffer.Length - length))
        {
            value.CopyTo(buffer.AsSpan(length));
            _length = length + value.Length;
            return;
        }

        Grow(value.Length);
        value.CopyTo(_buffer.AsSpan(_length));
        _length += value.Length;
    }

    public void AppendInvariant(int value)
    {
        EnsureCapacity(11); // int.MinValue
        var success = value.TryFormat(_buffer.AsSpan(_length), out var charsWritten, format: default, CultureInfo.InvariantCulture);
        Debug.Assert(success);
        _length += charsWritten;
    }

    /// <summary>Appends a number in hexadecimal, on at least 4 digits.</summary>
    public void AppendHex4(int value)
    {
        EnsureCapacity(8);
        var success = value.TryFormat(_buffer.AsSpan(_length), out var charsWritten, "X4", CultureInfo.InvariantCulture);
        Debug.Assert(success);
        _length += charsWritten;
    }

    public override readonly string ToString() => new(_buffer, 0, _length);

    /// <summary>Gives the array back to the pool. The buffer is empty afterward, and can still be used.</summary>
    public void Return()
    {
        var buffer = _buffer;
        _buffer = [];
        _length = 0;
        if (buffer.Length > 0)
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AppendWithGrow(char value)
    {
        EnsureCapacity(1);
        _buffer[_length++] = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureCapacity(int additionalLength)
    {
        if ((uint)additionalLength > (uint)(_buffer.Length - _length))
        {
            Grow(additionalLength);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int additionalLength)
    {
        var requiredLength = (long)_length + additionalLength;
        if (requiredLength > Array.MaxLength)
            throw new InvalidOperationException("The serialized text is longer than the maximum length of a string.");

        var newLength = (int)Math.Min(Array.MaxLength, Math.Max(requiredLength, Math.Max(InitialCapacity, (long)_buffer.Length * 2)));
        var newBuffer = ArrayPool<char>.Shared.Rent(newLength);
        _buffer.AsSpan(0, _length).CopyTo(newBuffer);

        var oldBuffer = _buffer;
        _buffer = newBuffer;
        if (oldBuffer.Length > 0)
        {
            ArrayPool<char>.Shared.Return(oldBuffer);
        }
    }
}
