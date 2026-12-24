using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Tds.Protocol;

namespace Meziantou.Framework.TdsServer.Fuzz;

/// <summary>Self-tests of the checks of the fuzz targets: they must reject the broken outputs they are written to catch.</summary>
public sealed class TdsServerFuzzTargetsTests
{
    private const int PacketSize = 4096;

    private static readonly TdsClientProtocol Protocol = new(TdsClientProtocol.Tds74, IsJsonSupported: false);

    // A tabular result made of a DONE token, in one TDS packet
    private static readonly byte[] DoneResponse = TdsWire.Message(TdsWire.TabularResult, [0xFD, 0x00, 0x00, 0x00, 0x00, 0, 0, 0, 0, 0, 0, 0, 0]);

    [Fact]
    public void CheckSmpResponses_SessionReopenedAfterFin()
    {
        byte[] output =
        [
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, DoneResponse),
            .. TdsWire.SmpPacket(0x08, 0, 2, 4, DoneResponse),
            .. TdsWire.SmpPacket(0x04, 0, 2, 4),
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, DoneResponse),
            .. TdsWire.SmpPacket(0x02, 0, 1, 6),
        ];

        Assert.Equal(3, TdsServerFuzzTargets.CheckSmpResponses(output, PacketSize, Protocol).Count);
    }

    [Fact]
    public void CheckSmpResponses_RepeatedSequenceNumberWithoutFin_Fails()
    {
        byte[] output =
        [
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, DoneResponse),
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, DoneResponse),
        ];

        Assert.Throws<FuzzAssertionException>(() => TdsServerFuzzTargets.CheckSmpResponses(output, PacketSize, Protocol));
    }

    [Theory]
    [InlineData(0x02, 2u)]
    [InlineData(0x02, 0u)]
    [InlineData(0x04, 2u)]
    public void CheckSmpResponses_ControlPacketWithAnotherSequenceNumber_Fails(byte flags, uint sequenceNumber)
    {
        byte[] output =
        [
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, DoneResponse),
            .. TdsWire.SmpPacket(flags, 0, sequenceNumber, 6),
        ];

        Assert.Throws<FuzzAssertionException>(() => TdsServerFuzzTargets.CheckSmpResponses(output, PacketSize, Protocol));
    }

    [Fact]
    public void CheckSmpResponses_SkippedSequenceNumber_Fails()
    {
        byte[] output =
        [
            .. TdsWire.SmpPacket(0x08, 0, 1, 4, DoneResponse),
            .. TdsWire.SmpPacket(0x08, 0, 3, 4, DoneResponse),
        ];

        Assert.Throws<FuzzAssertionException>(() => TdsServerFuzzTargets.CheckSmpResponses(output, PacketSize, Protocol));
    }
}
