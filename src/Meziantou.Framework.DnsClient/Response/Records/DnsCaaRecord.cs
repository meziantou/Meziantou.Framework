namespace Meziantou.Framework.DnsClient.Response.Records;

/// <summary>Represents a DNS CAA record for certification authority authorization (RFC 8659).</summary>
public sealed class DnsCaaRecord : DnsRecord
{
    private DnsCharacterString _tag;
    private DnsCharacterString _value;

    /// <summary>Gets the flags byte.</summary>
    public byte Flags { get; internal set; }

    /// <summary>Gets the property tag (e.g., "issue", "issuewild", "iodef"), decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="TagBytes"/> to get the octets.</summary>
    public string Tag { get => _tag.Text; internal set => _tag.Text = value; }

    /// <summary>Gets the octets of the property tag, as the server sent them.</summary>
    public ReadOnlyMemory<byte> TagBytes { get => _tag.Bytes; internal set => _tag.Bytes = value; }

    /// <summary>Gets the property value, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="ValueBytes"/> to get the octets.</summary>
    public string Value { get => _value.Text; internal set => _value.Text = value; }

    /// <summary>Gets the octets of the property value, as the server sent them.</summary>
    public ReadOnlyMemory<byte> ValueBytes { get => _value.Bytes; internal set => _value.Bytes = value; }
}
