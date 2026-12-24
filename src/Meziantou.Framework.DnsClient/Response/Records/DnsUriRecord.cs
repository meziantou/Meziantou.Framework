namespace Meziantou.Framework.DnsClient.Response.Records;

/// <summary>Represents a DNS URI record (RFC 7553).</summary>
public sealed class DnsUriRecord : DnsRecord
{
    private DnsCharacterString _target;

    /// <summary>Gets the priority. Lower values are preferred.</summary>
    public ushort Priority { get; internal set; }

    /// <summary>Gets the weight for load balancing.</summary>
    public ushort Weight { get; internal set; }

    /// <summary>Gets the URI target, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="TargetBytes"/> to get the octets.</summary>
    public string Target { get => _target.Text; internal set => _target.Text = value; }

    /// <summary>Gets the octets of the URI target, as the server sent them.</summary>
    public ReadOnlyMemory<byte> TargetBytes { get => _target.Bytes; internal set => _target.Bytes = value; }
}
