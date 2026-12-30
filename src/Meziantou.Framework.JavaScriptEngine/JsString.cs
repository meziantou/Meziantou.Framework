using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A JavaScript string: a sequence of UTF-16 code units (lone surrogates allowed). A concatenation creates a rope, which
/// is flattened the first time its characters are read. When a rope read by index extends a string that was also a rope
/// read by index, it is flattened in a buffer that has room after its characters: the parts that the next ropes add to it are
/// appended to the same buffer, so appending a character and reading one in a loop does not copy the string again and again.
/// A long part of a string (<see cref="Slice"/>) is a slice, which refers to the characters of the string without copying
/// them, so consuming the start of a string in a loop does not copy the rest of it each time either. The functions that
/// read the characters with <see cref="AsSpan()"/> or <see cref="GetSegment"/> do not copy them; <see cref="ToString"/> does, once.
/// </summary>
[DebuggerDisplay("{ToString()}")]
internal sealed class JsString : JsCell, IEquatable<JsString>
{
    /// <summary>The maximum length of a string, the one of V8: half of the maximum length of a .NET string, so that the message of an error can contain a string of any length.</summary>
    public const int MaxLength = 0x1FFFFFE8;

    // Concatenations shorter than this are flattened immediately
    private const int MinRopeLength = 64;

    // A shorter part of a string is copied: the copy costs about as much as the slice
    internal const int MinSliceLength = 256;

    // A slice keeps the whole string alive: it has at least the length of the string divided by this. A shorter part is
    // copied. Consuming a string from its start copies it each time its length is divided by this, a linear cost overall
    internal const int MaxSliceRetentionFactor = 2;

    // Hashing or comparing a string of this length or more counts work
    private const int LongLength = 1 << 12;

    // The _source of the ropes that were flattened by a read by index: a string built from them is likely to be extended
    // and read again. A buffer costs twice the length of the string, plus a copy when a function needs a .NET string.
    private static readonly object ReadByIndex = new();

    private static readonly JsString[] SingleCharacters = CreateSingleCharacters();

    public static readonly JsString Empty = new(string.Empty);

    // The fields are packed: a string is the most common value of a script, with the numbers
    private string? _value;

    // The JsString on the left of a concatenation that is not flattened, or the StringBuffer whose first Length characters
    // are the characters of the string (when _value is set too, the buffer is kept for the concatenations that extend it),
    // or ReadByIndex (_value is set),
    // or the .NET string whose Length characters at _offset are the characters of the string (a slice that is not flattened)
    private object? _source;

    // The string on the right of a concatenation that is not flattened
    private JsString? _right;

    // The hash code, or 0 when it is not computed yet
    private int _hashCode;

    private readonly int _offset;

    private JsString(string value)
        : base(JsValueKind.String)
    {
        _value = value;
        Length = value.Length;
    }

    private JsString(JsString left, JsString right)
        : base(JsValueKind.String)
    {
        _source = left;
        _right = right;
        Length = left.Length + right.Length;
    }

    private JsString(string source, int offset, int length)
        : base(JsValueKind.String)
    {
        _source = source;
        _offset = offset;
        Length = length;
    }

    public int Length { get; }

    public bool IsEmpty => Length == 0;

    public char this[int index]
    {
        get
        {
            if (_value is { } value)
                return value[index];

            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Length, nameof(index));
            if (_source is StringBuffer buffer)
                return buffer.Chars[index];

            if (_source is string source)
                return source[_offset + index];

            return ReadRope(index);
        }
    }

    /// <summary>Flattens a rope to read one of its characters.</summary>
    private char ReadRope(int index)
    {
        var leftmost = this;
        while (leftmost._source is JsString left)
        {
            leftmost = left;
        }

        if (leftmost._source is StringBuffer || ReferenceEquals(leftmost._source, ReadByIndex))
            return FlattenToBuffer(leftmost).Chars[index];

        Flatten();
        _source = ReadByIndex;
        return _value![index];
    }

    /// <summary>
    /// Gets a part of the string: a slice, which shares its characters, when the part is long and is a large part of the
    /// characters it keeps alive; a copy otherwise. A slice of a slice refers to the characters of the original string.
    /// </summary>
    public JsString Slice(int start, int length)
    {
        if (length == Length)
            return this;

        if (length == 0)
            return Empty;

        GetSegment(out var text, out var offset);
        if (length >= MinSliceLength && (long)length * MaxSliceRetentionFactor >= text.Length)
            return new JsString(text, offset + start, length);

        JsEngine.EnsureCurrentCanAllocate((long)length * sizeof(char));
        return Create(text.Substring(offset + start, length));
    }

    /// <summary>Gets the characters of the string as a part of a .NET string: a slice is not flattened.</summary>
    public void GetSegment(out string text, out int offset)
    {
        if (_value is null && _source is string source)
        {
            text = source;
            offset = _offset;
            return;
        }

        text = ToString();
        offset = 0;
    }

    /// <summary>Gets the characters of the string: a slice is not flattened.</summary>
    public ReadOnlySpan<char> AsSpan()
    {
        if (TryGetFlatChars(out var chars))
            return chars;

        return ToString();
    }

    /// <summary>Gets a part of the characters of the string: a slice is not flattened.</summary>
    public ReadOnlySpan<char> AsSpan(int start, int length) => AsSpan().Slice(start, length);

    public static JsString Create(string value)
    {
        if (value.Length == 0)
            return Empty;

        if (value.Length == 1 && value[0] < SingleCharacters.Length)
            return SingleCharacters[value[0]];

        return new JsString(value);
    }

    public static JsString Create(char value) => value < SingleCharacters.Length ? SingleCharacters[value] : new JsString(value.ToString());

    /// <summary>Concatenates two strings (a RangeError is thrown by the caller when the result is too long: see <see cref="CanConcat"/>).</summary>
    public static JsString Concat(JsString left, JsString right)
    {
        if (left.Length == 0)
            return right;

        if (right.Length == 0)
            return left;

        var length = (long)left.Length + right.Length;
        if (length > MaxLength)
            throw new InvalidOperationException("The string is too long");

        if (length < MinRopeLength)
            return new JsString(string.Concat(left.ToString(), right.ToString()));

        return new JsString(left, right);
    }

    public static bool CanConcat(JsString left, JsString right) => (long)left.Length + right.Length <= MaxLength;

    /// <summary>
    /// Concatenates the parts of a template literal: the literal texts (one more than the substitutions) and the
    /// substitutions between them, strings or numbers (written as Number::toString). The parts shorter than
    /// <see cref="MinRopeLength"/> are copied, the consecutive ones to a single flat string; the longer parts are not
    /// copied (as with <see cref="Concat"/>, building a string from a long one costs nothing): the result is a rope of
    /// them and of the flat strings. The caller checked the length (it is at most <see cref="MaxLength"/>).
    /// </summary>
    public static JsString ConcatTemplate(ReadOnlySpan<JsString> strings, ReadOnlySpan<JsValue> substitutions)
    {
        Debug.Assert(strings.Length == substitutions.Length + 1, "A template has one more text than substitutions");
        var builder = new TemplateBuilder(stackalloc char[TemplateBuilder.InitialCapacity]);
        try
        {
            for (var i = 0; i < substitutions.Length; i++)
            {
                builder.Append(strings[i]);
                var substitution = substitutions[i];
                if (substitution.IsNumber)
                {
                    builder.Append(substitution.NumberValue);
                }
                else
                {
                    builder.Append((JsString)substitution.Cell!);
                }
            }

            builder.Append(strings[^1]);
            return builder.ToJsString();
        }
        finally
        {
            // The memory limit of the script can stop the build
            builder.Dispose();
        }
    }

    public override string ToString()
    {
        if (_value is not null)
            return _value;

        Flatten();
        return _value!;
    }

    private void Flatten()
    {
        JsEngine.CountCurrentLongWork(Length);

        // A concatenation allocates nothing: the memory limit of the script is checked when the string is built
        JsEngine.EnsureCurrentCanAllocate((long)Length * sizeof(char));
        if (_source is StringBuffer buffer)
        {
            _value = new string(buffer.Chars, 0, Length);

            // The buffer is kept while a concatenation can extend it
            if (buffer.Length != Length)
            {
                _source = null;
            }

            return;
        }

        _value = string.Create(Length, this, static (span, root) => root.CopyTo(span, start: 0));
        _source = null;
        _right = null;
    }

    /// <summary>Flattens a rope in a buffer: the buffer of its leftmost part when it can be extended, a new one otherwise.</summary>
    private StringBuffer FlattenToBuffer(JsString leftmost)
    {
        StringBuffer buffer;
        int start;
        if (leftmost._source is StringBuffer leftmostBuffer && leftmostBuffer.Chars.Length >= Length && Interlocked.CompareExchange(ref leftmostBuffer.Length, Length, leftmost.Length) == leftmost.Length)
        {
            // The characters of the leftmost part are already in the buffer, and no other string uses the characters after them
            buffer = leftmostBuffer;
            start = leftmost.Length;
        }
        else
        {
            // Room for the next concatenations
            var capacity = (int)Math.Min((long)Length * 2, MaxLength);
            JsEngine.EnsureCurrentCanAllocate((long)capacity * sizeof(char));
            buffer = new StringBuffer(new char[capacity], Length);
            start = 0;
        }

        JsEngine.CountCurrentLongWork(Length - start);
        CopyTo(buffer.Chars.AsSpan(0, Length), start);
        _source = buffer;
        _right = null;
        return buffer;
    }

    /// <summary>Copies the characters [start, Length) of the string to the same positions of the destination.</summary>
    private void CopyTo(Span<char> destination, int start)
    {
        // Iterative, so that a deep rope does not overflow the stack. Each part is copied at its position, in any order: a
        // concatenation copies its flat part and continues with the other one, and the stack only holds the right part of
        // the concatenations whose two parts are ropes (a rope built by appending or prepending needs none)
        Stack<(JsString Node, int Position)>? stack = null;
        var node = this;
        var position = 0;
        while (true)
        {
            if (position + node.Length > start)
            {
                if (node.TryGetFlatChars(out var chars))
                {
                    CopyPart(chars, position, destination, start);
                }
                else
                {
                    var left = (JsString)node._source!;
                    var right = node._right!;
                    var rightPosition = position + left.Length;
                    if (left.TryGetFlatChars(out var leftChars))
                    {
                        CopyPart(leftChars, position, destination, start);
                        node = right;
                        position = rightPosition;
                        continue;
                    }

                    if (right.TryGetFlatChars(out var rightChars))
                    {
                        CopyPart(rightChars, rightPosition, destination, start);
                    }
                    else
                    {
                        (stack ??= new Stack<(JsString Node, int Position)>()).Push((right, rightPosition));
                    }

                    node = left;
                    continue;
                }
            }

            if (stack is null || !stack.TryPop(out var next))
                return;

            (node, position) = next;
        }

        // Copies the characters of a part at position that are at or after start
        static void CopyPart(ReadOnlySpan<char> chars, int position, Span<char> destination, int start)
        {
            var skip = start - position;
            if (skip <= 0)
            {
                chars.CopyTo(destination[position..]);
            }
            else if (skip < chars.Length)
            {
                chars[skip..].CopyTo(destination[start..]);
            }
        }
    }

    /// <summary>Gets the characters of a string that is not a rope (a slice is not flattened).</summary>
    private bool TryGetFlatChars(out ReadOnlySpan<char> chars)
    {
        if (_value is { } value)
        {
            chars = value;
            return true;
        }

        if (_source is StringBuffer buffer)
        {
            chars = buffer.Chars.AsSpan(0, Length);
            return true;
        }

        if (_source is string source)
        {
            chars = source.AsSpan(_offset, Length);
            return true;
        }

        chars = default;
        return false;
    }

    public bool Equals([NotNullWhen(true)] JsString? other)
    {
        if (other is null)
            return false;

        if (ReferenceEquals(this, other))
            return true;

        if (Length != other.Length)
            return false;

        if (Length >= LongLength)
        {
            if (_hashCode != 0 && other._hashCode != 0 && _hashCode != other._hashCode)
                return false;

            JsEngine.CountCurrentWork(Length);
        }

        if (_value is { } value && other._value is { } otherValue)
            return string.Equals(value, otherValue, StringComparison.Ordinal);

        return AsSpan().SequenceEqual(other.AsSpan());
    }

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is JsString other && Equals(other);

    public override int GetHashCode() => _hashCode is not 0 and var hashCode ? hashCode : ComputeHashCode();

    private int ComputeHashCode()
    {
        if (Length >= LongLength)
        {
            JsEngine.CountCurrentWork(Length);
        }

        var hashCode = string.GetHashCode(AsSpan(), StringComparison.Ordinal);
        _hashCode = hashCode == 0 ? 1 : hashCode;
        return _hashCode;
    }

    /// <summary>The characters of strings: each string uses the first characters (its length); a concatenation can append characters after the last ones in use.</summary>
    private sealed class StringBuffer(char[] chars, int length)
    {
        public readonly char[] Chars = chars;

        // The number of characters in use
        public int Length = length;
    }

    /// <summary>The parts of a template literal (<see cref="ConcatTemplate"/>): the flat string being built, and the rope of the previous parts.</summary>
    private ref struct TemplateBuilder
    {
        public const int InitialCapacity = 256;

        // The characters of the flat string being built (the short parts since the last long one); when it is a single
        // string, that string (its characters are not copied)
        private Span<char> _chunk;
        private char[]? _rented;
        private int _chunkLength;
        private JsString? _chunkString;
        private JsString? _result;

        public TemplateBuilder(Span<char> chunk)
        {
            _chunk = chunk;
        }

        public void Append(JsString value)
        {
            var length = value.Length;
            if (length == 0)
                return;

            if (length >= MinRopeLength)
            {
                Flush();
                AppendPart(value);
                return;
            }

            if (_chunkLength == 0)
            {
                _chunkString = value;
                _chunkLength = length;
                return;
            }

            var chars = value.ToString();
            chars.CopyTo(Reserve(length));
            _chunkLength += length;
        }

        public void Append(double value)
        {
            _chunkLength += NumberFormatting.Format(value, Reserve(NumberFormatting.MaxLength));
        }

        public JsString ToJsString()
        {
            Flush();
            return _result ?? Empty;
        }

        /// <summary>Returns the buffer rented from the pool, if any.</summary>
        public void Dispose()
        {
            if (_rented is not null)
            {
                ArrayPool<char>.Shared.Return(_rented);
                _rented = null;
            }
        }

        /// <summary>Gets the free characters after the flat string (at least <paramref name="count"/>), where the characters of a single string are copied first.</summary>
        private Span<char> Reserve(int count)
        {
            var required = (long)_chunkLength + count;
            if (required > _chunk.Length)
            {
                // The memory limit of the script is checked before a large buffer is rented
                var capacity = (int)Math.Min(Math.Max(required, (long)_chunk.Length * 2), Array.MaxLength);
                JsEngine.EnsureCurrentCanAllocate((long)capacity * sizeof(char));
                var rented = ArrayPool<char>.Shared.Rent(capacity);
                if (_chunkString is null)
                {
                    _chunk[.._chunkLength].CopyTo(rented);
                }

                if (_rented is not null)
                {
                    ArrayPool<char>.Shared.Return(_rented);
                }

                _rented = rented;
                _chunk = rented;
            }

            if (_chunkString is { } chunkString)
            {
                chunkString.ToString().CopyTo(_chunk);
                _chunkString = null;
            }

            return _chunk[_chunkLength..];
        }

        private void Flush()
        {
            if (_chunkLength == 0)
                return;

            JsString part;
            if (_chunkString is not null)
            {
                part = _chunkString;
                _chunkString = null;
            }
            else
            {
                JsEngine.EnsureCurrentCanAllocate((long)_chunkLength * sizeof(char));
                var chars = _chunk[.._chunkLength];
                part = chars is [var c] && c < SingleCharacters.Length ? SingleCharacters[c] : new JsString(new string(chars));
            }

            _chunkLength = 0;
            AppendPart(part);
        }

        // A rope joins a part of MinRopeLength characters or more (as the ropes Concat creates): only the long parts are not in the flat strings
        private void AppendPart(JsString part) => _result = _result is null ? part : new JsString(_result, part);
    }

    private static JsString[] CreateSingleCharacters()
    {
        var result = new JsString[128];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new JsString(((char)i).ToString());
        }

        return result;
    }
}
