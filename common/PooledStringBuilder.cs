using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

/// <summary>
/// Builds a string in a buffer rented from <see cref="ArrayPool{T}.Shared"/>, which <see cref="Dispose"/> returns: unlike
/// <see cref="System.Text.StringBuilder"/>, writing a text does not allocate the chunks that hold it, only the string at the
/// end.
/// </summary>
/// <remarks>
/// <para>
/// It is a class, so it can be a field and be shared by several objects. For a short text built in a single method, use
/// <c>ValueStringBuilder</c>, which can start in a buffer on the stack.
/// </para>
/// <para>
/// A builder that is not disposed is collected like any other object, with its buffer, which the pool allows.
/// </para>
/// </remarks>
internal sealed partial class PooledStringBuilder : IDisposable
{
    private const int MinimumGrowCapacity = 256;

    private char[] _buffer;
    private int _length;

    /// <summary>Initializes a builder.</summary>
    /// <param name="capacity">The number of characters the buffer has at first. When it is 0, the buffer is rented by the first append.</param>
    public PooledStringBuilder(int capacity = 0)
    {
        _buffer = capacity > 0 ? ArrayPool<char>.Shared.Rent(capacity) : [];
    }

    public int Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _length;
    }

    /// <summary>Gets the last character, or <c>\0</c> when the text is empty.</summary>
    public char LastChar
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _length > 0 ? _buffer[_length - 1] : '\0';
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledStringBuilder Append(char value)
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
            GrowAndAppend(value);
        }

        return this;
    }

    public PooledStringBuilder Append(char value, int repeatCount)
    {
        if (repeatCount > 0)
        {
            EnsureCapacity(repeatCount);
            _buffer.AsSpan(_length, repeatCount).Fill(value);
            _length += repeatCount;
        }

        return this;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledStringBuilder Append(string? value)
    {
        if (value is not null)
        {
            Append(value.AsSpan());
        }

        return this;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledStringBuilder Append(ReadOnlySpan<char> value)
    {
        EnsureCapacity(value.Length);
        value.CopyTo(_buffer.AsSpan(_length));
        _length += value.Length;
        return this;
    }

    /// <summary>Appends a number, formatted with the invariant culture.</summary>
    public PooledStringBuilder Append(int value)
    {
        EnsureCapacity(11); // int.MinValue
        var success = value.TryFormat(_buffer.AsSpan(_length), out var written, provider: CultureInfo.InvariantCulture);
        Debug.Assert(success);
        _length += written;
        return this;
    }

    public void Insert(int index, ReadOnlySpan<char> value)
    {
        EnsureCapacity(value.Length);
        _buffer.AsSpan(index, _length - index).CopyTo(_buffer.AsSpan(index + value.Length));
        value.CopyTo(_buffer.AsSpan(index));
        _length += value.Length;
    }

    public void Remove(int index, int count)
    {
        _buffer.AsSpan(index + count, _length - index - count).CopyTo(_buffer.AsSpan(index));
        _length -= count;
    }

    /// <summary>Removes the characters after the first <paramref name="length"/> ones.</summary>
    public void Truncate(int length)
    {
        Debug.Assert(length >= 0 && length <= _length);
        _length = length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear() => _length = 0;

    /// <summary>Gets the text. The span is valid until the next change of the builder.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<char> AsSpan() => _buffer.AsSpan(0, _length);

    /// <summary>Returns the text. The builder keeps it, and can still be used.</summary>
    public override string ToString()
    {
        OnAllocating((long)_length * sizeof(char));
        return new string(_buffer, 0, _length);
    }

    /// <summary>Returns the buffer to the pool. The builder is empty afterward, and can still be used: the next append rents another buffer.</summary>
    public void Dispose()
    {
        var buffer = _buffer;
        _buffer = [];
        _length = 0;
        if (buffer.Length > 0)
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureCapacity(int additionalLength)
    {
        if (additionalLength > _buffer.Length - _length)
        {
            Grow(additionalLength);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowAndAppend(char value)
    {
        Grow(1);
        _buffer[_length++] = value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int additionalLength)
    {
        var requiredLength = (long)_length + additionalLength;
        if (requiredLength > Array.MaxLength)
        {
            ThrowTextTooLong();
        }

        var newLength = (int)Math.Min(Array.MaxLength, Math.Max(requiredLength, Math.Max(MinimumGrowCapacity, (long)_buffer.Length * 2)));
        OnAllocating((long)newLength * sizeof(char));
        var newBuffer = ArrayPool<char>.Shared.Rent(newLength);
        _buffer.AsSpan(0, _length).CopyTo(newBuffer);

        var oldBuffer = _buffer;
        _buffer = newBuffer;
        if (oldBuffer.Length > 0)
        {
            ArrayPool<char>.Shared.Return(oldBuffer);
        }
    }

    [DoesNotReturn]
    private static void ThrowTextTooLong()
    {
        OnTextTooLong();
        throw new InvalidOperationException("The text is longer than the maximum length of a string.");
    }

    /// <summary>Lets a project that includes this file throw its own exception when the text does not fit in an array.</summary>
    static partial void OnTextTooLong();

    /// <summary>Lets a project that includes this file check a memory limit before the buffer grows, and before the string is created.</summary>
    static partial void OnAllocating(long byteCount);
}
