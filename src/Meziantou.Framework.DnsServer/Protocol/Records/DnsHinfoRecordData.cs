namespace Meziantou.Framework.DnsServer.Protocol.Records;

/// <summary>Represents a DNS HINFO (host information) record (RFC 1035).</summary>
public sealed class DnsHinfoRecordData : DnsResourceRecordData
{
    private DnsCharacterString _cpu = new("");
    private DnsCharacterString _os = new("");

    /// <summary>Gets or sets the CPU type, encoded in UTF-8. This is another view of <see cref="CpuBytes"/>: setting one replaces the other.</summary>
    public string Cpu
    {
        get => _cpu.Text;
        set => _cpu = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the CPU type. This is another view of <see cref="Cpu"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> CpuBytes
    {
        get => _cpu.Bytes;
        set => _cpu = new DnsCharacterString(value);
    }

    internal DnsCharacterString CpuString => _cpu;

    /// <summary>Gets or sets the operating system, encoded in UTF-8. This is another view of <see cref="OsBytes"/>: setting one replaces the other.</summary>
    public string Os
    {
        get => _os.Text;
        set => _os = new DnsCharacterString(value);
    }

    /// <summary>Gets or sets the octets of the operating system. This is another view of <see cref="Os"/>: setting one replaces the other.</summary>
    public ReadOnlyMemory<byte> OsBytes
    {
        get => _os.Bytes;
        set => _os = new DnsCharacterString(value);
    }

    internal DnsCharacterString OsString => _os;
}
