using System.Buffers;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The characters of the result of Array.prototype.join and %TypedArray%.prototype.join, in a pooled buffer.</summary>
internal struct JoinBuffer(int capacity) : IDisposable
{
    private char[] _buffer = ArrayPool<char>.Shared.Rent(Math.Max(capacity, 16));
    private int _length;

    /// <summary>Appends characters, and returns their number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Append(ReadOnlySpan<char> value)
    {
        var length = _length;
        if (value.Length > _buffer.Length - length)
        {
            Grow(value.Length);
        }

        // The separators, and many elements, are a single character
        if (value.Length == 1)
        {
            _buffer[length] = value[0];
        }
        else
        {
            value.CopyTo(_buffer.AsSpan(length));
        }

        _length = length + value.Length;
        return value.Length;
    }

    /// <summary>Appends Number::toString(value, 10), and returns its length.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Append(double value)
    {
        if (NumberFormatting.TryGetSmallInteger(value) is { } smallInteger)
            return Append(smallInteger);

        // The length of the text must be known to grow the buffer: it can be near the maximum length of a string
        if (NumberFormatting.MaxLength > _buffer.Length - _length)
        {
            Span<char> text = stackalloc char[NumberFormatting.MaxLength];
            return Append(text[..NumberFormatting.Format(value, text)]);
        }

        var written = NumberFormatting.Format(value, _buffer.AsSpan(_length));
        _length += written;
        return written;
    }

    /// <summary>Appends characters <paramref name="repeatCount"/> times, and counts the work.</summary>
    public void Append(ReadOnlySpan<char> value, long repeatCount)
    {
        StringOperations.CheckLength(_length + (repeatCount * value.Length));
        if (value.IsEmpty || repeatCount <= 0)
            return;

        if (value.Length == 1)
        {
            var count = (int)repeatCount;
            if (count > _buffer.Length - _length)
            {
                Grow(count);
            }

            JsEngine.CountCurrentWork(count);
            _buffer.AsSpan(_length, count).Fill(value[0]);
            _length += count;
            return;
        }

        for (long i = 0; i < repeatCount; i++)
        {
            JsEngine.CountCurrentWork(Append(value) + 1);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int additional)
    {
        var required = (long)_length + additional;
        StringOperations.CheckLength(required);
        JsEngine.EnsureCurrentCanAllocate(required * sizeof(char));
        var grown = ArrayPool<char>.Shared.Rent((int)Math.Min(Math.Max(required, (long)_buffer.Length * 2), JsString.MaxLength));
        _buffer.AsSpan(0, _length).CopyTo(grown);
        ArrayPool<char>.Shared.Return(_buffer);
        _buffer = grown;
    }

    public readonly override string ToString()
    {
        StringOperations.CheckLength(_length);
        JsEngine.EnsureCurrentCanAllocate((long)_length * sizeof(char));
        return new string(_buffer, 0, _length);
    }

    public void Dispose()
    {
        ArrayPool<char>.Shared.Return(_buffer);
        _buffer = [];
    }
}
