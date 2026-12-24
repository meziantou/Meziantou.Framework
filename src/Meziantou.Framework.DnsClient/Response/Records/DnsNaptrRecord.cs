namespace Meziantou.Framework.DnsClient.Response.Records;

/// <summary>Represents a DNS NAPTR record for naming authority pointer (RFC 3403).</summary>
public sealed class DnsNaptrRecord : DnsRecord
{
    private DnsCharacterString _flags;
    private DnsCharacterString _services;
    private DnsCharacterString _regexp;

    /// <summary>Gets the order value.</summary>
    public ushort Order { get; internal set; }

    /// <summary>Gets the preference value.</summary>
    public ushort Preference { get; internal set; }

    /// <summary>Gets the flags string, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="FlagsBytes"/> to get the octets.</summary>
    public string Flags { get => _flags.Text; internal set => _flags.Text = value; }

    /// <summary>Gets the octets of the flags string, as the server sent them.</summary>
    public ReadOnlyMemory<byte> FlagsBytes { get => _flags.Bytes; internal set => _flags.Bytes = value; }

    /// <summary>Gets the service string, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="ServicesBytes"/> to get the octets.</summary>
    public string Services { get => _services.Text; internal set => _services.Text = value; }

    /// <summary>Gets the octets of the service string, as the server sent them.</summary>
    public ReadOnlyMemory<byte> ServicesBytes { get => _services.Bytes; internal set => _services.Bytes = value; }

    /// <summary>Gets the regular expression, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="RegexpBytes"/> to get the octets.</summary>
    public string Regexp { get => _regexp.Text; internal set => _regexp.Text = value; }

    /// <summary>Gets the octets of the regular expression, as the server sent them.</summary>
    public ReadOnlyMemory<byte> RegexpBytes { get => _regexp.Bytes; internal set => _regexp.Bytes = value; }

    /// <summary>Gets the replacement domain name.</summary>
    public string Replacement { get; internal set; } = "";
}
