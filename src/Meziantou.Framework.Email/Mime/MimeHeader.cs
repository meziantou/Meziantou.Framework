using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email;

/// <summary>A header field of a message or of a MIME part.</summary>
public sealed class MimeHeader
{
    private object? _parsedValue;

    private MimeHeader(string name, string rawValue)
    {
        Name = name;
        RawValue = rawValue;
    }

    /// <summary>Initializes a new instance of the <see cref="MimeHeader"/> class with the bytes of a header that was read. Its value is decoded when it is needed.</summary>
    /// <param name="name">The name of the header.</param>
    /// <param name="rawBytes">The bytes of the header, with its name and its line breaks.</param>
    internal MimeHeader(string name, byte[] rawBytes)
    {
        Name = name;
        RawBytes = rawBytes;
    }

    /// <summary>Gets the name of the header, such as <c>Subject</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the value as it is in the message: unfolded, with its encoded words ([RFC 2047]) and its comments.</summary>
    public string RawValue => field ??= MimeParser.DecodeRawValue(RawBytes);

    /// <summary>Gets the value with its encoded words decoded. It is on one line: the line breaks an encoded word can contain are replaced by spaces.</summary>
    public string Value => MimeEncoding.DecodeHeaderValue(RawValue).ReplaceLineEndings(" ");

    /// <summary>Gets the value of a Content-Type header, parsed once. It is shared: it must not be modified, nor returned to the user.</summary>
    internal MimeContentType SharedContentType
    {
        get
        {
            if (_parsedValue is not MimeContentType value)
            {
                _parsedValue = value = MimeContentType.Parse(RawValue);
            }

            return value;
        }
    }

    /// <summary>Gets the value of a Content-Disposition header, parsed once. It is shared: it must not be modified, nor returned to the user.</summary>
    internal MimeContentDisposition SharedContentDisposition
    {
        get
        {
            if (_parsedValue is not MimeContentDisposition value)
            {
                _parsedValue = value = MimeContentDisposition.Parse(RawValue);
            }

            return value;
        }
    }

    /// <summary>
    /// Gets the value of a Content-Transfer-Encoding header in lowercase. It is a token, in which encoded words are not decoded
    /// ([RFC 2047] 5), and that comments can surround ([RFC 2045] 6.1). As email clients do, a token between quotes is read
    /// without them, and what follows the token, such as a parameter, is ignored.
    /// </summary>
    internal string TransferEncoding
    {
        get
        {
            var tokenizer = new MimeTokenizer(RawValue);
            var value = tokenizer.ReadValue(";,").Trim();
            return (value.Length > 0 ? value : RawValue.ReplaceLineEndings(" ").Trim()).ToLowerInvariant();
        }
    }

    /// <summary>Returns the header to write with a content encoded again: this one, or a valid one when the value of this one is a known encoding with an invalid syntax, such as <c>"base64"</c> or <c>base64;</c>.</summary>
    internal MimeHeader GetValidTransferEncoding()
    {
        var tokenizer = new MimeTokenizer(RawValue);
        var token = tokenizer.ReadToken(";,\"");
        tokenizer.SkipCfws();
        var encoding = TransferEncoding;
        return (tokenizer.IsAtEnd && token.Length > 0) || encoding is not ("7bit" or "8bit" or "binary" or "base64" or "quoted-printable") ? this : CreateRaw(Name, encoding);
    }

    /// <summary>The bytes of the header as read, line breaks included, so that writing a message that was read keeps it unchanged.</summary>
    internal byte[]? RawBytes { get; }

    /// <summary>Creates a header whose value is a text: it is encoded ([RFC 2047]) when it is not ASCII.</summary>
    /// <param name="name">The name of the header.</param>
    /// <param name="value">The text.</param>
    /// <returns>The header.</returns>
    /// <exception cref="ArgumentException">The name is empty or contains a character other than the printable ASCII characters, or a colon.</exception>
    public static MimeHeader Create(string name, string value)
    {
        ValidateName(name);
        ArgumentNullException.ThrowIfNull(value);
        return new MimeHeader(name, MimeEncoding.EncodeHeaderText(value.ReplaceLineEndings(" ")));
    }

    /// <summary>Creates a header from a value that is already formatted, such as a list of addresses or a content type.</summary>
    /// <param name="name">The name of the header.</param>
    /// <param name="rawValue">The value, as it is written.</param>
    /// <returns>The header.</returns>
    /// <exception cref="ArgumentException">The name is empty or contains a character other than the printable ASCII characters, or a colon.</exception>
    public static MimeHeader CreateRaw(string name, string rawValue)
    {
        ValidateName(name);
        ArgumentNullException.ThrowIfNull(rawValue);
        return new MimeHeader(name, rawValue.ReplaceLineEndings(" "));
    }

    /// <summary>Checks that a name is a field name ([RFC 5322] 2.2): printable ASCII characters other than the colon, so that it cannot end the header or start another one.</summary>
    private static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        foreach (var c in name)
        {
            if (c is < '!' or > '~' or ':')
            {
                throw new ArgumentException("The name of a header must contain only printable ASCII characters other than the colon.", nameof(name));
            }
        }
    }

    /// <summary>Returns the name and the value of the header.</summary>
    /// <returns>The name and the value of the header.</returns>
    public override string ToString() => Name + ": " + Value;
}
