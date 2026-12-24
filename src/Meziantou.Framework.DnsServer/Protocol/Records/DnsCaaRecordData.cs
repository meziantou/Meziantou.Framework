namespace Meziantou.Framework.DnsServer.Protocol.Records;

/// <summary>Represents a DNS CAA (certification authority authorization) record (RFC 8659).</summary>
public sealed class DnsCaaRecordData : DnsResourceRecordData
{
    private DnsCharacterString _tag = new("");
    private DnsCharacterString _value = new("");

    /// <summary>Gets or sets the flags.</summary>
    public byte Flags { get; set; }

    /// <summary>Gets or sets the property tag (e.g., "issue", "issuewild", "iodef"), encoded in UTF-8. This is another view of <see cref="TagBytes"/>: setting one replaces the other.</summary>
    public string Tag
    {
        get => _tag.Text;
        set => _tag = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the property tag. This is another view of <see cref="Tag"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> TagBytes
    {
        get => _tag.Bytes;
        set => _tag = new DnsCharacterString(value);
    }

    internal DnsCharacterString TagString => _tag;

    /// <summary>Gets or sets the property value, encoded in UTF-8. This is another view of <see cref="ValueBytes"/>: setting one replaces the other.</summary>
    public string Value
    {
        get => _value.Text;
        set => _value = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the property value. This is another view of <see cref="Value"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> ValueBytes
    {
        get => _value.Bytes;
        set => _value = new DnsCharacterString(value);
    }

    internal DnsCharacterString ValueString => _value;
}
