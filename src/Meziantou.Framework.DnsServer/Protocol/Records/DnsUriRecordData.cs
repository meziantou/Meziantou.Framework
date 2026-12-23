namespace Meziantou.Framework.DnsServer.Protocol.Records;

/// <summary>Represents a DNS URI record (RFC 7553).</summary>
public sealed class DnsUriRecordData : DnsResourceRecordData
{
    private DnsCharacterString _target = new("");

    /// <summary>Gets or sets the priority.</summary>
    public ushort Priority { get; set; }

    /// <summary>Gets or sets the weight.</summary>
    public ushort Weight { get; set; }

    /// <summary>Gets or sets the target URI, encoded in UTF-8. This is another view of <see cref="TargetBytes"/>: setting one replaces the other.</summary>
    public string Target
    {
        get => _target.Text;
        set => _target = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the target URI. This is another view of <see cref="Target"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> TargetBytes
    {
        get => _target.Bytes;
        set => _target = new DnsCharacterString(value);
    }

    internal DnsCharacterString TargetString => _target;
}
