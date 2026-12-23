namespace Meziantou.Framework.DnsServer.Protocol.Records;

/// <summary>Represents a DNS NAPTR (naming authority pointer) record (RFC 3403).</summary>
public sealed class DnsNaptrRecordData : DnsResourceRecordData
{
    private DnsCharacterString _flags = new("");
    private DnsCharacterString _services = new("");
    private DnsCharacterString _regexp = new("");

    /// <summary>Gets or sets the order.</summary>
    public ushort Order { get; set; }

    /// <summary>Gets or sets the preference.</summary>
    public ushort Preference { get; set; }

    /// <summary>Gets or sets the flags, encoded in UTF-8. This is another view of <see cref="FlagsBytes"/>: setting one replaces the other.</summary>
    public string Flags
    {
        get => _flags.Text;
        set => _flags = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the flags. This is another view of <see cref="Flags"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> FlagsBytes
    {
        get => _flags.Bytes;
        set => _flags = new DnsCharacterString(value);
    }

    internal DnsCharacterString FlagsString => _flags;

    /// <summary>Gets or sets the services, encoded in UTF-8. This is another view of <see cref="ServicesBytes"/>: setting one replaces the other.</summary>
    public string Services
    {
        get => _services.Text;
        set => _services = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the services. This is another view of <see cref="Services"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> ServicesBytes
    {
        get => _services.Bytes;
        set => _services = new DnsCharacterString(value);
    }

    internal DnsCharacterString ServicesString => _services;

    /// <summary>Gets or sets the regular expression, encoded in UTF-8. This is another view of <see cref="RegexpBytes"/>: setting one replaces the other.</summary>
    public string Regexp
    {
        get => _regexp.Text;
        set => _regexp = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the regular expression. This is another view of <see cref="Regexp"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> RegexpBytes
    {
        get => _regexp.Bytes;
        set => _regexp = new DnsCharacterString(value);
    }

    internal DnsCharacterString RegexpString => _regexp;

    /// <summary>Gets or sets the replacement domain name.</summary>
    public string Replacement { get; set; } = "";
}
