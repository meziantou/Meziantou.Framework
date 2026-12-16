namespace Meziantou.Framework.WebTransport.Http3;

// The characters HTTP/3 allows in field names and values (RFC 9114, sections 4.1.2 and 4.2; RFC 9110, section 5.5)
internal static class HttpFieldValidation
{
    // A field name is a token in lowercase. A pseudo-header is a ':' followed by such a name.
    public static bool IsValidName(string name, bool allowPseudoHeader)
    {
        var token = allowPseudoHeader && name is [':', ..] ? name.AsSpan(1) : name.AsSpan();
        return IsLowercaseToken(token);
    }

    // The value of a field a peer sent: NUL, CR and LF make the message malformed
    public static bool IsValidReceivedValue(string value) => !value.AsSpan().ContainsAny('\0', '\r', '\n');

    // The value of a field this endpoint sends: no NUL, CR or LF, and no whitespace around the value
    public static bool IsValidValue(string value)
    {
        if (!IsValidReceivedValue(value))
            return false;

        return value.Length == 0 || (!IsWhitespace(value[0]) && !IsWhitespace(value[^1]));
    }

    // Validates the headers of a request or a response the application adds, and lowercases their names
    public static void AddHeaders(List<QPackField> fields, IEnumerable<KeyValuePair<string, string>>? headers, string paramName)
    {
        if (headers is null)
            return;

        foreach (var header in headers)
        {
            var name = header.Key;
            var value = header.Value;
            if (!IsToken(name))
                throw new ArgumentException($"The header name '{name}' is not a valid HTTP field name.", paramName);

            if (!IsValidValue(value))
                throw new ArgumentException($"The value of the header '{name}' contains NUL, CR or LF, or starts or ends with whitespace.", paramName);

            var lowercaseName = name.ToLowerInvariant();
            if (IsConnectionSpecific(lowercaseName, value))
                throw new ArgumentException($"The header '{name}' is connection-specific: HTTP/3 does not use it.", paramName);

            fields.Add(new(lowercaseName, value));
        }
    }

    // Throws an Http3ProtocolException (H3_MESSAGE_ERROR) when a received field is malformed
    public static void ValidateReceivedFields(List<QPackField> fields)
    {
        foreach (var field in fields)
        {
            if (!IsValidName(field.Name, allowPseudoHeader: true))
                throw new Http3ProtocolException(Http3ErrorCode.MessageError, "The message has an invalid field name.");

            if (!IsValidReceivedValue(field.Value))
                throw new Http3ProtocolException(Http3ErrorCode.MessageError, "The message has a field value with NUL, CR or LF.");

            if (IsConnectionSpecific(field.Name, field.Value))
                throw new Http3ProtocolException(Http3ErrorCode.MessageError, "The message has a connection-specific field.");
        }
    }

    // Connection-specific fields do not exist in HTTP/3: a message that has one is malformed (RFC 9114, section 4.2)
    public static bool IsConnectionSpecific(string lowercaseName, string value)
    {
        return lowercaseName is "connection" or "keep-alive" or "proxy-connection" or "transfer-encoding" or "upgrade"
            || (lowercaseName == "te" && !string.Equals(value, "trailers", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsLowercaseToken(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
            return false;

        foreach (var c in value)
        {
            if (!IsTokenChar(c) || char.IsAsciiLetterUpper(c))
                return false;
        }

        return true;
    }

    private static bool IsToken(string value)
    {
        if (value.Length == 0)
            return false;

        foreach (var c in value)
        {
            if (!IsTokenChar(c))
                return false;
        }

        return true;
    }

    // tchar = "!" / "#" / "$" / "%" / "&" / "'" / "*" / "+" / "-" / "." / "^" / "_" / "`" / "|" / "~" / DIGIT / ALPHA
    private static bool IsTokenChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';

    private static bool IsWhitespace(char c) => c is ' ' or '\t';
}
