using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

public ref partial struct Utf8TomlReader
{
    /// <summary>
    /// Gets the decoded value of the current string, key segment or comment.
    /// </summary>
    /// <exception cref="InvalidOperationException">The current token is not a string, a key segment or a comment.</exception>
    public readonly string GetString()
    {
        EnsureTextToken();
        return Utf8TomlStringDecoder.GetString(ValueSpan, _token.Flags);
    }

    /// <summary>
    /// Copies the decoded UTF-8 value of the current string, key segment or comment to <paramref name="utf8Destination"/>.
    /// </summary>
    /// <returns>The number of bytes written.</returns>
    /// <remarks>The value is never longer than <see cref="ValueSpan"/>.</remarks>
    public readonly int CopyString(Span<byte> utf8Destination)
    {
        EnsureTextToken();
        return Utf8TomlStringDecoder.CopyTo(ValueSpan, _token.Flags, utf8Destination);
    }

    /// <summary>
    /// Copies the decoded value of the current string, key segment or comment to <paramref name="destination"/>.
    /// </summary>
    /// <returns>The number of characters written.</returns>
    /// <remarks>The value has at most as many characters as <see cref="ValueSpan"/> has bytes.</remarks>
    public readonly int CopyString(Span<char> destination)
    {
        EnsureTextToken();
        return Utf8TomlStringDecoder.CopyTo(ValueSpan, _token.Flags, destination);
    }

    /// <summary>Compares the decoded value of the current string or key segment to UTF-8 text, without allocating.</summary>
    public readonly bool ValueTextEquals(ReadOnlySpan<byte> utf8Text)
    {
        EnsureTextToken();
        return Utf8TomlStringDecoder.ValueEquals(ValueSpan, _token.Flags, utf8Text);
    }

    /// <summary>Compares the decoded value of the current string or key segment to text, without allocating.</summary>
    public readonly bool ValueTextEquals(ReadOnlySpan<char> text)
    {
        EnsureTextToken();
        return Utf8TomlStringDecoder.ValueEquals(ValueSpan, _token.Flags, text);
    }

    /// <summary>Compares the decoded value of the current string or key segment to text, without allocating.</summary>
    public readonly bool ValueTextEquals(string? text) => text is not null && ValueTextEquals(text.AsSpan());

    /// <summary>Gets the value of the current integer.</summary>
    /// <exception cref="InvalidOperationException">The current token is not an integer.</exception>
    public readonly long GetInt64()
    {
        if (_token.Type != Utf8TomlTokenType.Integer)
        {
            throw CreateInvalidTokenTypeException("an integer");
        }

        return _token.Data;
    }

    /// <summary>Gets the value of the current integer.</summary>
    public readonly bool TryGetInt64(out long value)
    {
        if (_token.Type != Utf8TomlTokenType.Integer)
        {
            value = 0;
            return false;
        }

        value = _token.Data;
        return true;
    }

    /// <summary>Gets the value of the current float, or of the current integer converted to a <see cref="double"/>.</summary>
    /// <exception cref="InvalidOperationException">The current token is not a number.</exception>
    public readonly double GetDouble()
    {
        if (!TryGetDouble(out var value))
        {
            throw CreateInvalidTokenTypeException("a number");
        }

        return value;
    }

    /// <summary>Gets the value of the current float, or of the current integer converted to a <see cref="double"/>.</summary>
    public readonly bool TryGetDouble(out double value)
    {
        return TryGetDouble(_token, out value);
    }

    internal static bool TryGetDouble(in TokenData token, out double value)
    {
        switch (token.Type)
        {
            case Utf8TomlTokenType.Float:
                value = BitConverter.Int64BitsToDouble(token.Data);
                return true;
            case Utf8TomlTokenType.Integer:
                value = token.Data;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    /// <summary>Gets the value of the current number as a <see cref="decimal"/>, parsed from its text to keep its digits.</summary>
    public readonly bool TryGetDecimal(out decimal value)
    {
        return TryGetDecimal(_buffer, _token, out value);
    }

    internal static bool TryGetDecimal(ReadOnlySpan<byte> buffer, in TokenData token, out decimal value)
    {
        switch (token.Type)
        {
            case Utf8TomlTokenType.Integer when (token.Flags & (Utf8TomlTokenFlags.Hexadecimal | Utf8TomlTokenFlags.Octal | Utf8TomlTokenFlags.Binary)) != Utf8TomlTokenFlags.None:
                value = token.Data;
                return true;
            case Utf8TomlTokenType.Integer:
            case Utf8TomlTokenType.Float:
                return TomlNumberParser.TryParseDecimal(token.GetValue(buffer), token.Flags, out value);
            default:
                value = 0;
                return false;
        }
    }

    /// <summary>Gets the value of the current boolean.</summary>
    /// <exception cref="InvalidOperationException">The current token is not a boolean.</exception>
    public readonly bool GetBoolean()
    {
        if (_token.Type != Utf8TomlTokenType.Boolean)
        {
            throw CreateInvalidTokenTypeException("a boolean");
        }

        return _token.Data != 0;
    }

    /// <summary>Gets the value of the current date or time.</summary>
    /// <exception cref="InvalidOperationException">The current token is not a date or a time.</exception>
    public readonly TomlDateTime GetTomlDateTime()
    {
        if (!TryGetTomlDateTime(out var value))
        {
            throw CreateInvalidTokenTypeException("a date or a time");
        }

        return value;
    }

    /// <summary>Gets the value of the current date or time.</summary>
    public readonly bool TryGetTomlDateTime(out TomlDateTime value)
    {
        return TryGetTomlDateTime(_buffer, _token, out value);
    }

    internal static bool TryGetTomlDateTime(ReadOnlySpan<byte> buffer, in TokenData token, out TomlDateTime value)
    {
        const int DateLength = 11; // With the separator before the time
        const int TimeLength = 8;
        TomlDateTimeKind kind;
        var fractionStart = DateLength + TimeLength;
        var end = token.ValueLength;
        var offset = TimeSpan.Zero;
        switch (token.Type)
        {
            case Utf8TomlTokenType.OffsetDateTime when (token.Flags & Utf8TomlTokenFlags.UtcOffset) != Utf8TomlTokenFlags.None:
                kind = TomlDateTimeKind.OffsetDateTimeByZ;
                end--;
                break;
            case Utf8TomlTokenType.OffsetDateTime:
                kind = TomlDateTimeKind.OffsetDateTimeByNumber;
                end -= TomlDateTimeParser.OffsetLength;
                offset = TomlDateTimeParser.ReadOffset(token.GetValue(buffer)[end..]);
                break;
            case Utf8TomlTokenType.LocalDateTime:
                kind = TomlDateTimeKind.LocalDateTime;
                break;
            case Utf8TomlTokenType.LocalDate:
                kind = TomlDateTimeKind.LocalDate;
                break;
            case Utf8TomlTokenType.LocalTime:
                kind = TomlDateTimeKind.LocalTime;
                fractionStart = TimeLength;
                break;
            default:
                value = default;
                return false;
        }

        // The reader validated the text, whose only optional parts are the seconds and their fraction, after a dot
        var precision = Math.Clamp(end - fractionStart - 1, 0, TomlDateTimeParser.MaxFractionalSecondDigits);
        value = new TomlDateTime(new DateTimeOffset(token.Data, offset), precision, kind);
        return true;
    }

    /// <summary>Gets the value of the current offset date-time, local date-time or local date as a <see cref="DateTimeOffset"/>.</summary>
    public readonly bool TryGetDateTimeOffset(out DateTimeOffset value)
    {
        if (_token.Type != Utf8TomlTokenType.LocalTime && TryGetTomlDateTime(out var dateTime))
        {
            value = dateTime.DateTime;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Gets the value of the current local date.</summary>
    public readonly bool TryGetDateOnly(out DateOnly value)
    {
        if (_token.Type == Utf8TomlTokenType.LocalDate && TryGetTomlDateTime(out var dateTime))
        {
            value = DateOnly.FromDateTime(dateTime.DateTime.DateTime);
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Gets the value of the current local time.</summary>
    public readonly bool TryGetTimeOnly(out TimeOnly value)
    {
        if (_token.Type == Utf8TomlTokenType.LocalTime && TryGetTomlDateTime(out var dateTime))
        {
            value = TimeOnly.FromDateTime(dateTime.DateTime.DateTime);
            return true;
        }

        value = default;
        return false;
    }

    private readonly void EnsureTextToken()
    {
        if (_token.Type is not (Utf8TomlTokenType.String or Utf8TomlTokenType.PropertyName or Utf8TomlTokenType.Comment))
        {
            throw CreateInvalidTokenTypeException("a string, a key or a comment");
        }
    }

    private readonly InvalidOperationException CreateInvalidTokenTypeException(string expected)
    {
        return new InvalidOperationException($"Cannot get the value of a token of type '{_token.Type}' as {expected}.");
    }
}
