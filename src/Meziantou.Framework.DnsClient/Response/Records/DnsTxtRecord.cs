namespace Meziantou.Framework.DnsClient.Response.Records;

/// <summary>Represents a DNS TXT record containing text strings (RFC 1035).</summary>
public sealed class DnsTxtRecord : DnsRecord
{
    private IReadOnlyList<string>? _text;

    /// <summary>Gets the text strings, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="TextBytes"/> to get the octets.</summary>
    public IReadOnlyList<string> Text
    {
        get => _text ??= [.. TextBytes.Select(bytes => Encoding.UTF8.GetString(bytes.Span))];
        internal set
        {
            TextBytes = [.. value.Select(text => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(text))];
            _text = value;
        }
    }

    /// <summary>Gets the octets of the text strings, as the server sent them.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> TextBytes
    {
        get;
        internal set
        {
            field = value;
            _text = null;
        }
    } = [];
}
