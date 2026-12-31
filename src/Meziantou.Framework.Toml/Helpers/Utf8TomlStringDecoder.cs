using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace Meziantou.Framework.Toml.Helpers;

// Decodes the escape sequences of the TOML basic strings. The input was validated by Utf8TomlReader.
internal static class Utf8TomlStringDecoder
{
    private const int StackallocThreshold = 256;

    public static bool IsRaw(Utf8TomlTokenFlags flags) => (flags & Utf8TomlTokenFlags.RawValue) != Utf8TomlTokenFlags.None;

    // An escape sequence is never shorter once decoded: \xHH is at most 2 bytes, \uHHHH 3 bytes and \UHHHHHHHH 4 bytes
    public static int GetMaxDecodedLength(int rawLength) => rawLength;

    public static string GetString(ReadOnlySpan<byte> raw, Utf8TomlTokenFlags flags)
    {
        if (IsRaw(flags))
        {
            return CreateString(raw);
        }

        byte[]? rented = null;
        var buffer = raw.Length <= StackallocThreshold ? stackalloc byte[StackallocThreshold] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            var length = Decode(raw, buffer);
            return CreateString(buffer[..length]);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, raw.Length);
            }
        }
    }

    // Encoding.GetString reads the text twice, to count the characters and to transcode them. Most strings are short and ASCII, so
    // their length is known.
    private static string CreateString(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return string.Empty;
        }

        return Ascii.IsValid(utf8)
            ? string.Create(utf8.Length, utf8, static (destination, source) => Ascii.ToUtf16(source, destination, out _))
            : Encoding.UTF8.GetString(utf8);
    }

    public static int CopyTo(ReadOnlySpan<byte> raw, Utf8TomlTokenFlags flags, Span<byte> destination)
    {
        if (IsRaw(flags))
        {
            raw.CopyTo(destination);
            return raw.Length;
        }

        if (destination.Length >= raw.Length)
        {
            return Decode(raw, destination);
        }

        byte[]? rented = null;
        var buffer = raw.Length <= StackallocThreshold ? stackalloc byte[StackallocThreshold] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            var length = Decode(raw, buffer);
            buffer[..length].CopyTo(destination);
            return length;
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, raw.Length);
            }
        }
    }

    public static int CopyTo(ReadOnlySpan<byte> raw, Utf8TomlTokenFlags flags, Span<char> destination)
    {
        if (IsRaw(flags))
        {
            return Transcode(raw, destination);
        }

        byte[]? rented = null;
        var buffer = raw.Length <= StackallocThreshold ? stackalloc byte[StackallocThreshold] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            var length = Decode(raw, buffer);
            return Transcode(buffer[..length], destination);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, raw.Length);
            }
        }
    }

    private static int Transcode(ReadOnlySpan<byte> utf8, Span<char> destination)
    {
        var status = Utf8.ToUtf16(utf8, destination, out _, out var written);
        if (status == OperationStatus.DestinationTooSmall)
        {
            throw new ArgumentException("The destination is too small.", nameof(destination));
        }

        return written;
    }

    public static bool ValueEquals(ReadOnlySpan<byte> raw, Utf8TomlTokenFlags flags, ReadOnlySpan<byte> other)
    {
        if (IsRaw(flags))
        {
            return raw.SequenceEqual(other);
        }

        // The decoded value is never longer than the raw value
        if (raw.Length < other.Length)
        {
            return false;
        }

        byte[]? rented = null;
        var buffer = raw.Length <= StackallocThreshold ? stackalloc byte[StackallocThreshold] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            var length = Decode(raw, buffer);
            return buffer[..length].SequenceEqual(other);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, raw.Length);
            }
        }
    }

    public static bool ValueEquals(ReadOnlySpan<byte> raw, Utf8TomlTokenFlags flags, ReadOnlySpan<char> other)
    {
        // An ASCII value is compared without transcoding the other value. Any other text is compared below.
        if (IsRaw(flags) && raw.Length == other.Length && Ascii.Equals(raw, other))
        {
            return true;
        }

        // A UTF-16 code unit is 1 to 3 UTF-8 bytes
        if (other.Length > raw.Length || (IsRaw(flags) && (long)other.Length * 3 < raw.Length))
        {
            return false;
        }

        var maxBytes = (long)other.Length * 3;
        if (maxBytes > int.MaxValue)
        {
            return false;
        }

        byte[]? rented = null;
        var buffer = maxBytes <= StackallocThreshold ? stackalloc byte[StackallocThreshold] : (rented = ArrayPool<byte>.Shared.Rent((int)maxBytes));
        try
        {
            var status = Utf8.FromUtf16(other, buffer, out _, out var written, replaceInvalidSequences: false);
            if (status != OperationStatus.Done)
            {
                // A lone surrogate is not a value TOML can contain
                return false;
            }

            return ValueEquals(raw, flags, buffer[..written]);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, (int)maxBytes);
            }
        }
    }

    // Decodes the content of a basic string, single-line or multi-line, into destination, which is at least as long as raw
    public static int Decode(ReadOnlySpan<byte> raw, Span<byte> destination)
    {
        var written = 0;
        var i = 0;
        while (i < raw.Length)
        {
            var index = raw[i..].IndexOf((byte)'\\');
            if (index < 0)
            {
                raw[i..].CopyTo(destination[written..]);
                written += raw.Length - i;
                break;
            }

            raw.Slice(i, index).CopyTo(destination[written..]);
            written += index;
            i += index + 1;
            var escape = raw[i];
            switch (escape)
            {
                case (byte)'b':
                    destination[written++] = (byte)'\b';
                    i++;
                    break;
                case (byte)'t':
                    destination[written++] = (byte)'\t';
                    i++;
                    break;
                case (byte)'n':
                    destination[written++] = (byte)'\n';
                    i++;
                    break;
                case (byte)'f':
                    destination[written++] = (byte)'\f';
                    i++;
                    break;
                case (byte)'r':
                    destination[written++] = (byte)'\r';
                    i++;
                    break;
                case (byte)'e':
                    destination[written++] = 0x1B;
                    i++;
                    break;
                case (byte)'"':
                    destination[written++] = (byte)'"';
                    i++;
                    break;
                case (byte)'\\':
                    destination[written++] = (byte)'\\';
                    i++;
                    break;
                case (byte)'x':
                    written += WriteScalar(ReadHex(raw.Slice(i + 1, 2)), destination[written..]);
                    i += 3;
                    break;
                case (byte)'u':
                    written += WriteScalar(ReadHex(raw.Slice(i + 1, 4)), destination[written..]);
                    i += 5;
                    break;
                case (byte)'U':
                    written += WriteScalar(ReadHex(raw.Slice(i + 1, 8)), destination[written..]);
                    i += 9;
                    break;
                default:
                    // A line ending backslash: skip the whitespace and the new lines
                    while (i < raw.Length && raw[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                    {
                        i++;
                    }

                    break;
            }
        }

        return written;
    }

    private static uint ReadHex(ReadOnlySpan<byte> digits)
    {
        var value = 0u;
        foreach (var digit in digits)
        {
            value = (value << 4) | (uint)Utf8TomlReader.HexDigitValue(digit);
        }

        return value;
    }

    private static int WriteScalar(uint value, Span<byte> destination)
    {
        return new Rune(value).EncodeToUtf8(destination);
    }
}
