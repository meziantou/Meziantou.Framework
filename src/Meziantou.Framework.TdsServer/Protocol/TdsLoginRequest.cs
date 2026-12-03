namespace Meziantou.Framework.Tds.Protocol;

internal sealed class TdsLoginRequest
{
    public string? UserName { get; init; }

    public string? Password { get; init; }

    public string? ApplicationName { get; init; }

    public string? Database { get; init; }

    public byte[] Sspi { get; init; } = [];

    /// <summary>Gets the TDS version the client speaks, such as 0x74000004 for TDS 7.4.</summary>
    public uint TdsVersion { get; init; }

    /// <summary>Gets the packet size the client asks for. 0 leaves the choice to the server.</summary>
    public uint PacketSize { get; init; }

    /// <summary>Gets a value indicating whether the client asked for integrated security (fIntSecurity).</summary>
    public bool IsIntegratedSecurity { get; init; }

    /// <summary>
    /// Gets the version of JSONSUPPORT that the client asks for in the FEATUREEXT block of LOGIN7, or 0 when it does not
    /// ask for it. Only such a client can read the json type (0xF4).
    /// </summary>
    public byte JsonSupportVersion { get; init; }

    public string? AuthenticationToken =>
        Sspi.Length > 0 ? Convert.ToBase64String(Sspi) : null;
}
