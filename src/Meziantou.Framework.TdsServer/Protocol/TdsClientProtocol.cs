namespace Meziantou.Framework.Tds.Protocol;

/// <summary>
/// What a client can read: the TDS version negotiated at login, and the features it asked for. The responses use the
/// layout and the types of that version, as SQL Server does for a client that speaks an older version.
/// </summary>
/// <param name="TdsVersion">The negotiated TDS version, as LOGINACK reports it.</param>
/// <param name="IsJsonSupported">Whether the client negotiated JSONSUPPORT, so it can read the json type.</param>
internal readonly record struct TdsClientProtocol(uint TdsVersion, bool IsJsonSupported)
{
    /// <summary>TDS 7.1 revision 1 (SQL Server 2000 SP1), the version of the SQL Server ODBC driver of Windows.</summary>
    public const uint Tds71 = 0x71000001;

    /// <summary>TDS 7.2 (SQL Server 2005).</summary>
    public const uint Tds72 = 0x72090002;

    /// <summary>TDS 7.3A (SQL Server 2008).</summary>
    public const uint Tds73A = 0x730A0003;

    /// <summary>TDS 7.3B (SQL Server 2008 R2).</summary>
    public const uint Tds73B = 0x730B0003;

    /// <summary>TDS 7.4 (SQL Server 2012 and later).</summary>
    public const uint Tds74 = 0x74000004;

    /// <summary>Gets the protocol of a client that speaks the latest version, before its login is read.</summary>
    public static TdsClientProtocol Latest { get; } = new(Tds74, IsJsonSupported: false);

    /// <summary>
    /// Gets a value indicating whether the client reads the 8-byte row count of DONE, the 4-byte line number of ERROR
    /// and INFO, the 4-byte user type of a column, and the types of TDS 7.2: the max types (sent in PLP chunks) and xml.
    /// A TDS 7.1 client reads the max types and xml as ntext and image.
    /// </summary>
    public bool IsTds72OrLater => TdsVersion >= Tds72;

    /// <summary>
    /// Gets a value indicating whether the client reads the date, time, datetime2 and datetimeoffset types of TDS 7.3.
    /// An older client reads them as nvarchar.
    /// </summary>
    public bool IsTds73OrLater => TdsVersion >= Tds73A;

    /// <summary>
    /// Returns the version the server speaks with a client that sends <paramref name="clientVersion"/> in LOGIN7: the
    /// highest version both speak, as SQL Server does. A version the server does not know, such as TDS 8.0
    /// (0x08000000), gets TDS 7.4.
    /// </summary>
    public static uint Negotiate(uint clientVersion)
    {
        return clientVersion switch
        {
            >= 0x70000000 and < Tds72 => Tds71,
            >= Tds72 and < Tds73A => Tds72,
            >= Tds73A and < Tds73B => Tds73A,
            >= Tds73B and < Tds74 => Tds73B,
            _ => Tds74,
        };
    }
}
