namespace Meziantou.Framework.DnsClient.Response.Records;

/// <summary>Represents a DNS HINFO record for host information (RFC 1035).</summary>
public sealed class DnsHinfoRecord : DnsRecord
{
    private DnsCharacterString _cpu;
    private DnsCharacterString _os;

    /// <summary>Gets the CPU type string, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="CpuBytes"/> to get the octets.</summary>
    public string Cpu { get => _cpu.Text; internal set => _cpu.Text = value; }

    /// <summary>Gets the octets of the CPU type string, as the server sent them.</summary>
    public ReadOnlyMemory<byte> CpuBytes { get => _cpu.Bytes; internal set => _cpu.Bytes = value; }

    /// <summary>Gets the OS type string, decoded as UTF-8. The sequences that are not valid UTF-8 are replaced: use <see cref="OsBytes"/> to get the octets.</summary>
    public string Os { get => _os.Text; internal set => _os.Text = value; }

    /// <summary>Gets the octets of the OS type string, as the server sent them.</summary>
    public ReadOnlyMemory<byte> OsBytes { get => _os.Bytes; internal set => _os.Bytes = value; }
}
