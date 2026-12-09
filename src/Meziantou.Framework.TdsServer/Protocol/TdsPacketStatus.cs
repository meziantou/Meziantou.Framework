namespace Meziantou.Framework.Tds.Protocol;

[Flags]
internal enum TdsPacketStatus : byte
{
    None = 0x00,
    EndOfMessage = 0x01,

    /// <summary>The client canceled the message while sending it, so the server must ignore it. <see cref="EndOfMessage"/> is also set (MS-TDS 2.2.3.1.2).</summary>
    Ignore = 0x02,
}
