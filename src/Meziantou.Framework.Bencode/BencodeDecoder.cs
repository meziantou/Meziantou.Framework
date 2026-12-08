namespace Meziantou.Framework.Bencode;

internal static class BencodeDecoder
{
    /// <summary>The maximum number of nested lists and dictionaries a bencode document may contain.</summary>
    /// <remarks>
    /// Parsing is recursive, so an unbounded nesting depth would overflow the stack, which cannot be caught.
    /// Real documents nest a handful of levels; this limit is far above any legitimate use.
    /// </remarks>
    public const int MaxDepth = 64;

    /// <summary>The maximum number of digits of a bencode integer, not counting its sign.</summary>
    /// <remarks>
    /// Integers can be larger than a <see cref="long"/>, but converting a very long run of digits to a
    /// <see cref="System.Numerics.BigInteger"/> takes time that grows faster than the input, so untrusted data could make
    /// parsing slow. 4096 digits is far above any legitimate use (a 4096-bit number has 1234 digits).
    /// </remarks>
    public const int MaxIntegerDigits = 4096;

    public static BencodeValue Parse(ReadOnlySpan<byte> data)
    {
        return Parse(data, source: null);
    }

    /// <summary>Parses a value whose strings are slices of <paramref name="data"/> instead of copies, so the data must not change.</summary>
    public static BencodeValue ParseWithoutCopy(ReadOnlyMemory<byte> data)
    {
        return Parse(data.Span, data);
    }

    private static BencodeValue Parse(ReadOnlySpan<byte> data, ReadOnlyMemory<byte>? source)
    {
        var index = 0;
        var value = ParseValue(data, source, ref index, depth: 0);
        if (index != data.Length)
            throw new FormatException("Unexpected trailing data after bencode value.");

        return value;
    }

    private static BencodeValue ParseValue(ReadOnlySpan<byte> data, ReadOnlyMemory<byte>? source, ref int index, int depth)
    {
        if (index >= data.Length)
            throw new FormatException("Unexpected end of bencode data.");

        var token = data[index];
        return token switch
        {
            (byte)'i' => ParseInteger(data, ref index),
            >= (byte)'0' and <= (byte)'9' => ParseString(data, source, ref index),
            (byte)'l' => ParseList(data, source, ref index, depth),
            (byte)'d' => ParseDictionary(data, source, ref index, depth),
            _ => throw new FormatException($"Invalid bencode token '{(char)token}' at position {index}."),
        };
    }

    private static BencodeInteger ParseInteger(ReadOnlySpan<byte> data, ref int index)
    {
        index++; // i
        var start = index;
        while (index < data.Length && data[index] != (byte)'e')
        {
            index++;
        }

        if (index >= data.Length)
            throw new FormatException("Unterminated bencode integer.");

        var value = ParseIntegerText(data[start..index]);
        index++; // e
        return value;
    }

    private static BencodeString ParseString(ReadOnlySpan<byte> data, ReadOnlyMemory<byte>? source, ref int index)
    {
        var lengthStart = index;
        while (index < data.Length && data[index] is >= (byte)'0' and <= (byte)'9')
        {
            index++;
        }

        if (lengthStart == index || index >= data.Length || data[index] != (byte)':')
            throw new FormatException("Invalid bencode string length format.");

        var lengthText = data[lengthStart..index];
        if (lengthText.Length > 1 && lengthText[0] == (byte)'0')
            throw new FormatException("Bencode string length cannot have leading zeroes.");

        // The text holds only digits, so NumberStyles.None accepts what the default style does. A length that overflows an int fails.
        if (!int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out var stringLength))
            throw new FormatException("Invalid bencode string length.");

        index++; // :
        if (data.Length - index < stringLength)
            throw new FormatException("Unexpected end of bencode string data.");

        var bytes = source?.Slice(index, stringLength) ?? data.Slice(index, stringLength).ToArray();
        index += stringLength;
        return new BencodeString(bytes);
    }

    private static BencodeList ParseList(ReadOnlySpan<byte> data, ReadOnlyMemory<byte>? source, ref int index, int depth)
    {
        EnsureDepth(depth);
        index++; // l
        var result = new BencodeList();
        while (true)
        {
            if (index >= data.Length)
                throw new FormatException("Unterminated bencode list.");

            if (data[index] == (byte)'e')
            {
                index++;
                return result;
            }

            result.Add(ParseValue(data, source, ref index, depth + 1));
        }
    }

    private static BencodeDictionary ParseDictionary(ReadOnlySpan<byte> data, ReadOnlyMemory<byte>? source, ref int index, int depth)
    {
        EnsureDepth(depth);
        var start = index;
        index++; // d
        var result = new BencodeDictionary();

        while (true)
        {
            if (index >= data.Length)
                throw new FormatException("Unterminated bencode dictionary.");

            if (data[index] == (byte)'e')
            {
                index++;
                result.SourceOffset = start;
                result.SourceLength = index - start;
                return result;
            }

            var key = ParseString(data, source, ref index);
            var value = ParseValue(data, source, ref index, depth + 1);
            try
            {
                // Without a source, the key is a copy of the data that only this dictionary references.
                // With one, the key is a slice of the source, which Add copies so the dictionary does not depend on the source.
                if (source is null)
                {
                    result.AddOwned(key, value);
                }
                else
                {
                    result.Add(key, value);
                }
            }
            catch (ArgumentException ex)
            {
                throw new FormatException("Duplicate bencode dictionary key.", ex);
            }
        }
    }

    private static void EnsureDepth(int depth)
    {
        if (depth >= MaxDepth)
            throw new FormatException($"Bencode data is nested too deeply. The maximum supported depth is {MaxDepth}.");
    }

    /// <summary>Converts the text between the 'i' and the 'e' of an integer, which must be its only encoding.</summary>
    public static BencodeInteger ParseIntegerText(ReadOnlySpan<byte> text)
    {
        if (!IsValidInteger(text))
            throw new FormatException("Invalid bencode integer format.");

        var digitCount = text[0] is (byte)'-' ? text.Length - 1 : text.Length;
        if (digitCount > MaxIntegerDigits)
            throw new FormatException($"The bencode integer has too many digits. The maximum supported is {MaxIntegerDigits}.");

        // 18 digits always fit in a long
        if (digitCount <= 18)
            return new BencodeInteger(long.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));

        return new BencodeInteger(System.Numerics.BigInteger.Parse(Encoding.ASCII.GetString(text), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
    }

    private static bool IsValidInteger(ReadOnlySpan<byte> value)
    {
        if (value.IsEmpty)
            return false;

        var offset = 0;
        if (value[0] == (byte)'-')
        {
            if (value.Length == 1)
                return false;

            if (value[1] == (byte)'0')
                return false;

            offset = 1;
        }
        else if (value.Length > 1 && value[0] == (byte)'0')
        {
            return false;
        }

        for (var i = offset; i < value.Length; i++)
        {
            if (value[i] is < (byte)'0' or > (byte)'9')
                return false;
        }

        return true;
    }
}
