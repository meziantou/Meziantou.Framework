using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Formatting;

/// <summary>
/// A text writer that behaves as a <see cref="StringWriter"/>, whose buffer is rented from <see cref="ArrayPool{T}.Shared"/>:
/// the serializers write the whole markup before reading it, so only the resulting string is allocated (the chunks of a
/// <see cref="StringBuilder"/> add up to the length of the result). The buffer is returned by <see cref="Release"/>, not by
/// <see cref="TextWriter.Dispose()"/>: as for a <see cref="StringWriter"/>, a disposed writer cannot be written, but its
/// content can still be read (a custom <see cref="HtmlMarkupWriter"/> may dispose its output).
/// </summary>
internal sealed class PooledStringWriter : TextWriter
{
    private const int InitialCapacity = 256;

    /// <summary>The length of the longest character reference that <see cref="WriteHtmlEscaped"/> writes.</summary>
    private const int MaxReferenceLength = 6;

    /// <summary>The number of characters without escape after which <see cref="CopyUntilHtmlEscape"/> searches the next escape before copying.</summary>
    private const int LongRunLength = 32;

    private static readonly UnicodeEncoding Utf16Encoding = new(bigEndian: false, byteOrderMark: false);

    private char[] _buffer = ArrayPool<char>.Shared.Rent(InitialCapacity);
    private int _length;
    private bool _disposed;

    public PooledStringWriter()
        : base(CultureInfo.InvariantCulture)
    {
    }

    public override Encoding Encoding => Utf16Encoding;

    public override void Write(char value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_length == _buffer.Length)
        {
            Grow(1);
        }

        _buffer[_length++] = value;
    }

    public override void Write(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Write(buffer.AsSpan(index, count));
    }

    public override void Write(ReadOnlySpan<char> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.Length > _buffer.Length - _length)
        {
            Grow(buffer.Length);
        }

        buffer.CopyTo(_buffer.AsSpan(_length));
        _length += buffer.Length;
    }

    public override void Write(string? value)
    {
        if (value is not null)
        {
            Write(value.AsSpan());
        }
    }

    /// <summary>
    /// Writes the same characters as <see cref="HtmlFormatter.WriteEscaped"/>, which calls this method. The characters are
    /// tested while they are copied to the buffer: in a text with many escapes, a search and a write for each run of a few
    /// characters cost more than the copy.
    /// </summary>
    public void WriteHtmlEscaped(ReadOnlySpan<char> value, bool attributeMode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (value.Length > _buffer.Length - _length)
        {
            Grow(value.Length);
        }

        // Most values have nothing to escape
        var count = CopyUntilHtmlEscape(value, _buffer.AsSpan(_length), attributeMode, out var scalarCount);
        _length += count;
        if (count < value.Length)
        {
            WriteHtmlEscapes(value[count..], scalarCount, attributeMode);
        }
    }

    /// <summary>Writes a value that starts with a character to escape.</summary>
    /// <param name="value">The value to write: the buffer has enough room for it, if none of its characters is escaped.</param>
    /// <param name="scalarCount">The number of characters to read one by one before searching the next escape.</param>
    /// <param name="attributeMode">Whether <c>"</c> is escaped.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteHtmlEscapes(ReadOnlySpan<char> value, int scalarCount, bool attributeMode)
    {
        var quoteBit = GetQuoteBit(attributeMode);
        var destination = _buffer.AsSpan(_length);
        var position = 0;
        var i = 0;

        // The characters before this position are read one by one, the next ones by blocks
        var scalarEnd = scalarCount;
        while (true)
        {
            while (i < scalarEnd)
            {
                var c = value[i++];
                if (!IsHtmlEscape(c, quoteBit))
                {
                    destination[position++] = c;
                    continue;
                }

                // There is always enough room for the characters that follow, if none of them is escaped
                if (destination.Length - position < MaxReferenceLength + value.Length - i)
                {
                    _length += position;
                    Grow(MaxReferenceLength + value.Length - i);
                    destination = _buffer.AsSpan(_length);
                    position = 0;
                }

                position += WriteReference(c, destination[position..]);
                if (value.Length - i < Vector128<ushort>.Count)
                {
                    scalarEnd = value.Length;
                }
            }

            if (i == value.Length)
                break;

            var count = CopyUntilHtmlEscape(value[i..], destination[position..], attributeMode, out scalarCount);
            i += count;
            position += count;
            scalarEnd = i + scalarCount;
        }

        _length += position;
    }

    private static int WriteReference(char value, Span<char> destination)
    {
        // The length of each reference is a constant, so the copy is a few instructions
        switch (value)
        {
            case '&':
                "&amp;".CopyTo(destination);
                return 5;
            case '<':
                "&lt;".CopyTo(destination);
                return 4;
            case '>':
                "&gt;".CopyTo(destination);
                return 4;
            case '"':
                "&quot;".CopyTo(destination);
                return 6;
            default:
                "&nbsp;".CopyTo(destination);
                return 6;
        }
    }

    /// <summary>
    /// Copies the characters that precede the first one to escape, and returns their number. The characters of
    /// <paramref name="destination"/> after them, up to the length of <paramref name="value"/>, may be overwritten.
    /// </summary>
    /// <param name="value">The characters to copy.</param>
    /// <param name="destination">The buffer, at least as long as <paramref name="value"/>.</param>
    /// <param name="attributeMode">Whether <c>"</c> is escaped.</param>
    /// <param name="scalarCount">
    /// The number of characters to read one by one after the copied ones: 0 at the end of the value, 1 when the escape is
    /// alone in its block, and the end of the block when it contains others (a new block for each of them is slower).
    /// </param>
    private static int CopyUntilHtmlEscape(ReadOnlySpan<char> value, Span<char> destination, bool attributeMode, out int scalarCount)
    {
        if (Vector128.IsHardwareAccelerated && value.Length >= Vector128<ushort>.Count)
        {
            var i = 0;
            var source = unsafe(MemoryMarshal.Cast<char, ushort>(value));
            var target = unsafe(MemoryMarshal.Cast<char, ushort>(destination));
            var quoteBits = Vector128.Create((ushort)GetQuoteBit(attributeMode));
            while (true)
            {
                var block = Vector128.Create(source.Slice(i, Vector128<ushort>.Count));
                block.CopyTo(target.Slice(i, Vector128<ushort>.Count));
                var escapes = Vector128.Equals(block | Vector128.Create((ushort)('<' ^ '>')), Vector128.Create((ushort)'>')) |
                    Vector128.Equals(block | quoteBits, Vector128.Create((ushort)'&')) |
                    Vector128.Equals(block, Vector128.Create((ushort)'\u00A0'));
                var mask = Vector128.Narrow(escapes, escapes).AsUInt64().ToScalar();
                if (mask != 0)
                {
                    // Each character is a byte of the mask
                    var index = BitOperations.TrailingZeroCount(mask) >> 3;
                    var hasOtherEscapes = (mask & ~(0xFFul << (index * 8))) != 0;
                    scalarCount = hasOtherEscapes ? Vector128<ushort>.Count - index : 1;
                    return i + index;
                }

                i += Vector128<ushort>.Count;
                if (i == value.Length)
                {
                    scalarCount = 0;
                    return i;
                }

                if (i >= LongRunLength)
                    return i + CopyLongRun(value[i..], destination[i..], attributeMode, out scalarCount);

                // The last block overlaps the previous one, whose characters are not escaped
                i = Math.Min(i, value.Length - Vector128<ushort>.Count);
            }
        }

        if (value.Length > LongRunLength)
            return CopyLongRun(value, destination, attributeMode, out scalarCount);

        var quoteBit = GetQuoteBit(attributeMode);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (IsHtmlEscape(c, quoteBit))
            {
                scalarCount = value.Length - i;
                return i;
            }

            destination[i] = c;
        }

        scalarCount = 0;
        return value.Length;
    }

    // '<' and '>' differ by one bit, as do '"' and '&': each pair is a single comparison
    private static int GetQuoteBit(bool attributeMode) => attributeMode ? '&' ^ '"' : 0;

    private static bool IsHtmlEscape(char value, int quoteBit) => (value | ('<' ^ '>')) == '>' || (value | quoteBit) == '&' || value == '\u00A0';

    private static int CopyLongRun(ReadOnlySpan<char> value, Span<char> destination, bool attributeMode, out int scalarCount)
    {
        var index = value.IndexOfAny(HtmlFormatter.GetEscapeChars(attributeMode));
        var count = index < 0 ? value.Length : index;
        value[..count].CopyTo(destination);
        scalarCount = index < 0 ? 0 : 1;
        return count;
    }

    public override string ToString() => new(_buffer, 0, _length);

    /// <summary>Returns the buffer to the pool: the writer is no longer usable.</summary>
    public void Release()
    {
        _disposed = true;
        var buffer = _buffer;
        _buffer = [];
        _length = 0;
        if (buffer.Length > 0)
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }

    private void Grow(int additionalCapacity)
    {
        var newBuffer = ArrayPool<char>.Shared.Rent(Math.Max(_buffer.Length * 2, _length + additionalCapacity));
        _buffer.AsSpan(0, _length).CopyTo(newBuffer);
        ArrayPool<char>.Shared.Return(_buffer);
        _buffer = newBuffer;
    }
}
