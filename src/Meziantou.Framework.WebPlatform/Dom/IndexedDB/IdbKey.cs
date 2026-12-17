using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The type of a key (https://w3c.github.io/IndexedDB/#key-type), in the order of the comparison of the keys.</summary>
internal enum IdbKeyType
{
    Number,
    Date,
    String,
    Binary,
    Array,
}

/// <summary>
/// A key of IndexedDB (https://w3c.github.io/IndexedDB/#key-construct): a number, a date, a string, a binary or an array of
/// keys. The keys are stored in their encoded form (<see cref="Encode"/>), whose bytes compare as the keys
/// (https://w3c.github.io/IndexedDB/#compare-two-keys): the backends order the keys with a byte comparison.
/// </summary>
/// <remarks>
/// <para>The encoding:</para>
/// <list type="bullet">
/// <item>a number: <c>0x10</c>, then the 8 bytes of the double, big-endian, with the sign bit flipped (all the bits for a negative number);</item>
/// <item>a date: <c>0x20</c>, then its time value encoded as a number;</item>
/// <item>a string: <c>0x30</c>, then its UTF-16 code units, big-endian, escaped, then <c>00 00</c>;</item>
/// <item>a binary: <c>0x40</c>, then its bytes, escaped, then <c>00 00</c>;</item>
/// <item>an array: <c>0x50</c>, then its items, then <c>0x01</c> (lower than the type bytes, so that a prefix sorts first).</item>
/// </list>
/// <para>The escaped bytes replace a <c>00</c> byte by <c>00 FF</c>, so that the terminator <c>00 00</c> sorts first.</para>
/// </remarks>
internal sealed class IdbKey : IComparable<IdbKey>, IEquatable<IdbKey>
{
    private const byte NumberTag = 0x10;
    private const byte DateTag = 0x20;
    private const byte StringTag = 0x30;
    private const byte BinaryTag = 0x40;
    private const byte ArrayTag = 0x50;
    private const byte ArrayEnd = 0x01;

    /// <summary>
    /// The maximum number of nested arrays of a key, as in Chromium (Firefox allows 64): a deeper array is not a valid key.
    /// </summary>
    public const int MaximumDepth = 2000;

    private byte[]? _encoded;

    private IdbKey(IdbKeyType type, double number = 0, string? text = null, byte[]? binary = null, IdbKey[]? items = null)
    {
        Type = type;
        Number = number;
        String = text;
        Binary = binary;
        Items = items;
    }

    public IdbKeyType Type { get; }

    /// <summary>The value of a number key, or the time value of a date key.</summary>
    public double Number { get; }

    public string? String { get; }

    public byte[]? Binary { get; }

    public IdbKey[]? Items { get; }

    // -0 is the same key as +0 (https://w3c.github.io/IndexedDB/#compare-two-keys compares the values)
    public static IdbKey FromNumber(double value) => double.IsNaN(value) ? throw new ArgumentOutOfRangeException(nameof(value)) : new(IdbKeyType.Number, number: value == 0 ? 0 : value);

    public static IdbKey FromDate(double timeValue) => double.IsNaN(timeValue) ? throw new ArgumentOutOfRangeException(nameof(timeValue)) : new(IdbKeyType.Date, number: timeValue == 0 ? 0 : timeValue);

    public static IdbKey FromString(string value) => new(IdbKeyType.String, text: value);

    public static IdbKey FromBinary(byte[] value) => new(IdbKeyType.Binary, binary: value);

    public static IdbKey FromArray(IdbKey[] items) => new(IdbKeyType.Array, items: items);

    /// <summary>Returns the encoded key (do not modify it).</summary>
    public byte[] Encode()
    {
        if (_encoded is null)
        {
            var buffer = new List<byte>();
            Write(buffer);
            _encoded = [.. buffer];
        }

        return _encoded;
    }

    /// <summary>Decodes an encoded key.</summary>
    /// <exception cref="FormatException">The bytes are not an encoded key.</exception>
    public static IdbKey Decode(ReadOnlySpan<byte> encoded)
    {
        var position = 0;
        var key = Read(encoded, ref position);
        if (position != encoded.Length)
            throw new FormatException("The key has trailing bytes");

        return key;
    }

    /// <summary>Compares two encoded keys (https://w3c.github.io/IndexedDB/#compare-two-keys).</summary>
    public static int Compare(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => Math.Sign(a.SequenceCompareTo(b));

    public int CompareTo(IdbKey? other) => other is null ? 1 : Compare(Encode(), other.Encode());

    public bool Equals([NotNullWhen(true)] IdbKey? other) => other is not null && Encode().AsSpan().SequenceEqual(other.Encode());

    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as IdbKey);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(Encode());
        return hash.ToHashCode();
    }

    public static bool operator ==(IdbKey? left, IdbKey? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(IdbKey? left, IdbKey? right) => !(left == right);

    public static bool operator <(IdbKey? left, IdbKey? right) => left is null ? right is not null : left.CompareTo(right) < 0;

    public static bool operator <=(IdbKey? left, IdbKey? right) => left is null || left.CompareTo(right) <= 0;

    public static bool operator >(IdbKey? left, IdbKey? right) => left is not null && left.CompareTo(right) > 0;

    public static bool operator >=(IdbKey? left, IdbKey? right) => left is null ? right is null : left.CompareTo(right) >= 0;

    public override string ToString()
    {
        // The items of the arrays being written and the index of their next item, without recursion (the arrays of a key
        // can be nested deeply)
        var result = new StringBuilder();
        var stack = new Stack<(IdbKey[] Items, int Index)>();
        var key = this;
        while (true)
        {
            switch (key.Type)
            {
                case IdbKeyType.Number:
                    result.Append(key.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case IdbKeyType.Date:
                    result.Append("Date(").Append(key.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(')');
                    break;
                case IdbKeyType.String:
                    result.Append('"').Append(key.String).Append('"');
                    break;
                case IdbKeyType.Binary:
                    result.Append("Binary(").Append(System.Convert.ToHexString(key.Binary!)).Append(')');
                    break;
                default:
                    result.Append('[');
                    stack.Push((key.Items!, 0));
                    break;
            }

            while (true)
            {
                if (!stack.TryPop(out var array))
                    return result.ToString();

                if (array.Index < array.Items.Length)
                {
                    if (array.Index > 0)
                    {
                        result.Append(", ");
                    }

                    stack.Push((array.Items, array.Index + 1));
                    key = array.Items[array.Index];
                    break;
                }

                result.Append(']');
            }
        }
    }

    /// <summary>
    /// Converts the key from its innermost items, without recursion (the arrays of a key can be nested deeply):
    /// <paramref name="convertItem"/> converts the keys that are not arrays, and <paramref name="convertArray"/> converts an
    /// array from its converted items. The items are converted in order, each array after its items.
    /// </summary>
    public T Convert<T>(Func<IdbKey, T> convertItem, Func<T[], T> convertArray)
    {
        if (Type != IdbKeyType.Array)
            return convertItem(this);

        // The items of the arrays being converted, their converted items and the index of their next item
        var stack = new Stack<(IdbKey[] Items, T[] Values, int Index)>();
        stack.Push((Items!, new T[Items!.Length], 0));
        while (true)
        {
            var (items, values, index) = stack.Pop();
            if (index < items.Length)
            {
                stack.Push((items, values, index + 1));
                var item = items[index];
                if (item.Type == IdbKeyType.Array)
                {
                    stack.Push((item.Items!, new T[item.Items!.Length], 0));
                }
                else
                {
                    values[index] = convertItem(item);
                }

                continue;
            }

            var value = convertArray(values);
            if (!stack.TryPeek(out var parent))
                return value;

            parent.Values[parent.Index - 1] = value;
        }
    }

    private void Write(List<byte> buffer)
    {
        // The items of the arrays being written and the index of their next item, without recursion (the arrays of a key
        // can be nested deeply)
        var stack = new Stack<(IdbKey[] Items, int Index)>();
        var key = this;
        while (true)
        {
            if (key.Type == IdbKeyType.Array)
            {
                buffer.Add(ArrayTag);
                stack.Push((key.Items!, 0));
            }
            else
            {
                key.WriteItem(buffer);
            }

            while (true)
            {
                if (!stack.TryPop(out var array))
                    return;

                if (array.Index < array.Items.Length)
                {
                    stack.Push((array.Items, array.Index + 1));
                    key = array.Items[array.Index];
                    break;
                }

                buffer.Add(ArrayEnd);
            }
        }
    }

    // Writes a key that is not an array
    private void WriteItem(List<byte> buffer)
    {
        switch (Type)
        {
            case IdbKeyType.Number:
                buffer.Add(NumberTag);
                WriteDouble(buffer, Number);
                break;
            case IdbKeyType.Date:
                buffer.Add(DateTag);
                WriteDouble(buffer, Number);
                break;
            case IdbKeyType.String:
                buffer.Add(StringTag);
                foreach (var c in String!)
                {
                    WriteEscaped(buffer, (byte)(c >> 8));
                    WriteEscaped(buffer, (byte)c);
                }

                buffer.Add(0);
                buffer.Add(0);
                break;
            default:
                buffer.Add(BinaryTag);
                foreach (var b in Binary!)
                {
                    WriteEscaped(buffer, b);
                }

                buffer.Add(0);
                buffer.Add(0);
                break;
        }

        static void WriteEscaped(List<byte> buffer, byte value)
        {
            buffer.Add(value);
            if (value == 0)
            {
                buffer.Add(0xFF);
            }
        }
    }

    private static void WriteDouble(List<byte> buffer, double value)
    {
        var bits = BitConverter.DoubleToInt64Bits(value);
        var sortable = bits < 0 ? (ulong)~bits : (ulong)bits ^ 0x8000_0000_0000_0000;
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, sortable);
        foreach (var b in bytes)
        {
            buffer.Add(b);
        }
    }

    private static double ReadDouble(ReadOnlySpan<byte> encoded, ref int position)
    {
        if (position + 8 > encoded.Length)
            throw new FormatException("The key is truncated");

        var sortable = BinaryPrimitives.ReadUInt64BigEndian(encoded[position..]);
        position += 8;
        var bits = (sortable & 0x8000_0000_0000_0000) != 0 ? (long)(sortable ^ 0x8000_0000_0000_0000) : ~(long)sortable;
        return BitConverter.Int64BitsToDouble(bits);
    }

    private static IdbKey Read(ReadOnlySpan<byte> encoded, ref int position)
    {
        // The items read of the arrays being read, without recursion (the arrays of a key can be nested deeply)
        var arrays = new List<List<IdbKey>>();
        while (true)
        {
            if (position >= encoded.Length)
                throw new FormatException(arrays.Count == 0 ? "The key is truncated" : "The array key is truncated");

            IdbKey key;
            if (arrays.Count > 0 && encoded[position] == ArrayEnd)
            {
                position++;
                key = FromArray([.. arrays[^1]]);
                arrays.RemoveAt(arrays.Count - 1);
            }
            else if (encoded[position] == ArrayTag)
            {
                position++;
                arrays.Add([]);
                continue;
            }
            else
            {
                key = ReadItem(encoded, ref position);
            }

            if (arrays.Count == 0)
                return key;

            arrays[^1].Add(key);
        }
    }

    // Reads a key that is not an array
    private static IdbKey ReadItem(ReadOnlySpan<byte> encoded, ref int position)
    {
        switch (encoded[position++])
        {
            case NumberTag:
                return FromNumber(ReadDouble(encoded, ref position));
            case DateTag:
                return FromDate(ReadDouble(encoded, ref position));
            case StringTag:
            {
                var bytes = ReadEscaped(encoded, ref position);
                if (bytes.Count % 2 != 0)
                    throw new FormatException("The string key has an odd number of bytes");

                var chars = new char[bytes.Count / 2];
                for (var i = 0; i < chars.Length; i++)
                {
                    chars[i] = (char)((bytes[2 * i] << 8) | bytes[(2 * i) + 1]);
                }

                return FromString(new string(chars));
            }

            case BinaryTag:
                return FromBinary([.. ReadEscaped(encoded, ref position)]);
            default:
                throw new FormatException("The key has an invalid type");
        }
    }

    private static List<byte> ReadEscaped(ReadOnlySpan<byte> encoded, ref int position)
    {
        var bytes = new List<byte>();
        while (true)
        {
            if (position >= encoded.Length)
                throw new FormatException("The key is truncated");

            var b = encoded[position++];
            if (b != 0)
            {
                bytes.Add(b);
                continue;
            }

            if (position >= encoded.Length)
                throw new FormatException("The key is truncated");

            var next = encoded[position++];
            if (next == 0)
                return bytes;

            if (next != 0xFF)
                throw new FormatException("The key has an invalid escape sequence");

            bytes.Add(0);
        }
    }
}
