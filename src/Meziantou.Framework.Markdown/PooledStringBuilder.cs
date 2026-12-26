using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Markdown;

/// <summary>
/// Builds a string in a buffer rented from <see cref="ArrayPool{T}.Shared"/>, which <see cref="Dispose"/> returns: unlike
/// <see cref="System.Text.StringBuilder"/>, writing a document does not allocate the chunks that hold the text, only the
/// string at the end.
/// </summary>
internal sealed class PooledStringBuilder : IDisposable
{
    private char[] _buffer;
    private int _length;

    public PooledStringBuilder(int capacity)
    {
        _buffer = ArrayPool<char>.Shared.Rent(Math.Max(capacity, 16));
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

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowAndAppend(char value)
    {
        Grow(1);
        _buffer[_length++] = value;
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
        if (value is not null && value.Length > 0)
        {
            Append(value.AsSpan());
        }

        return this;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public PooledStringBuilder Append(ReadOnlySpan<char> value)
    {
        var length = value.Length;
        if (length > 0)
        {
            EnsureCapacity(length);
            value.CopyTo(_buffer.AsSpan(_length));
            _length += length;
        }

        return this;
    }

    public PooledStringBuilder Append(int value)
    {
        EnsureCapacity(11);
        _ = value.TryFormat(_buffer.AsSpan(_length), out var written, provider: CultureInfo.InvariantCulture);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendHtmlEscaped(ReadOnlySpan<char> text)
    {
        var index = text.IndexOfAny(MarkdownHtmlRenderer.EscapedCharacters);
        if (index < 0)
        {
            Append(text);
            return;
        }

        AppendHtmlEscapedSlow(text, index);
    }

    public void AppendHtmlEscapedSlow(ReadOnlySpan<char> text, int index)
    {
        // Short/medium spans with escapes (e.g. HTML code lines) are written straight into _buffer in a single pass with
        // one capacity check instead of repeated SearchValues setups and tiny Memmove calls.
        while (true)
        {
            if (index > 0)
            {
                Append(text[..index]);
            }

            text = text[index..];
            if (text.Length <= 128)
            {
                EnsureCapacity(text.Length * 6);
                var buffer = _buffer;
                var pos = _length;
                for (var i = 0; i < text.Length; i++)
                {
                    var c = text[i];
                    switch (c)
                    {
                        case '&':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'a';
                            buffer[pos + 2] = 'm';
                            buffer[pos + 3] = 'p';
                            buffer[pos + 4] = ';';
                            pos += 5;
                            break;
                        case '<':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'l';
                            buffer[pos + 2] = 't';
                            buffer[pos + 3] = ';';
                            pos += 4;
                            break;
                        case '>':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'g';
                            buffer[pos + 2] = 't';
                            buffer[pos + 3] = ';';
                            pos += 4;
                            break;
                        case '"':
                            buffer[pos] = '&';
                            buffer[pos + 1] = 'q';
                            buffer[pos + 2] = 'u';
                            buffer[pos + 3] = 'o';
                            buffer[pos + 4] = 't';
                            buffer[pos + 5] = ';';
                            pos += 6;
                            break;
                        case '\0':
                            buffer[pos++] = '\uFFFD';
                            break;
                        default:
                            buffer[pos++] = c;
                            break;
                    }
                }

                _length = pos;
                return;
            }

            Append(text[0] switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                _ => "\uFFFD",
            });
            text = text[1..];
            if (text.IsEmpty)
            {
                return;
            }

            index = text.IndexOfAny(MarkdownHtmlRenderer.EscapedCharacters);
            if (index < 0)
            {
                Append(text);
                return;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<char> AsSpan() => _buffer.AsSpan(0, _length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear() => _length = 0;

    public override string ToString() => new(_buffer, 0, _length);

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
    private void EnsureCapacity(int count)
    {
        if (_buffer.Length - _length < count)
        {
            Grow(count);
        }
    }

    private void Grow(int count)
    {
        var buffer = ArrayPool<char>.Shared.Rent(Math.Max(_length + count, _buffer.Length * 2));
        _buffer.AsSpan(0, _length).CopyTo(buffer);
        var previous = _buffer;
        _buffer = buffer;
        if (previous.Length > 0)
        {
            ArrayPool<char>.Shared.Return(previous);
        }
    }
}
