#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using System.Text;
using Meziantou.Framework.MediaTags.Formats.Ogg;

namespace Meziantou.Framework.MediaTags.Benchmarks;

internal static class OggBenchmarkFiles
{
    private const uint SerialNumber = 0x12345678;

    /// <summary>Builds a single-stream Ogg Vorbis file: the three header packets, then audio pages of random data, as libvorbis lays them out.</summary>
    public static byte[] CreateVorbis(int audioLength)
    {
        var random = new Random(42);
        using var stream = new MemoryStream();
        uint sequence = 0;

        var identification = new byte[30];
        identification[0] = 0x01;
        "vorbis"u8.CopyTo(identification.AsSpan(1));
        BitConverter.TryWriteBytes(identification.AsSpan(12), 44_100);
        identification[29] = 0x01;
        WritePage(stream, OggPage.HeaderTypeBeginOfStream, 0, sequence++, [(byte)identification.Length], identification);

        var vendor = Encoding.ASCII.GetBytes("Xiph.Org libVorbis I 20200704 (Reducing Environment)");
        var comment = new byte[7 + 4 + vendor.Length + 4 + 1];
        comment[0] = 0x03;
        "vorbis"u8.CopyTo(comment.AsSpan(1));
        BitConverter.TryWriteBytes(comment.AsSpan(7), vendor.Length);
        vendor.CopyTo(comment.AsSpan(11));
        comment[^1] = 0x01;
        var setup = new byte[3000];
        random.NextBytes(setup);
        setup[0] = 0x05;
        "vorbis"u8.CopyTo(setup.AsSpan(1));

        // The comment and setup packets share the second page, as libvorbis writes them.
        var segments = new List<byte> { (byte)comment.Length };
        for (var remaining = setup.Length; ; remaining -= 255)
        {
            segments.Add((byte)Math.Min(255, remaining));
            if (remaining < 255)
                break;
        }

        WritePage(stream, 0, 0, sequence++, [.. segments], [.. comment, .. setup]);
        WriteAudioPages(stream, random, audioLength, sequence);

        return stream.ToArray();
    }

    /// <summary>Builds a single-stream Ogg Opus file: the two header packets, then audio pages of random data.</summary>
    public static byte[] CreateOpus(int audioLength)
    {
        using var stream = new MemoryStream();
        uint sequence = 0;

        byte[] identification = [.. "OpusHead"u8, 1, 2, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0];
        WritePage(stream, OggPage.HeaderTypeBeginOfStream, 0, sequence++, [(byte)identification.Length], identification);

        byte[] comment = [.. "OpusTags"u8, 7, 0, 0, 0, .. "libopus"u8, 0, 0, 0, 0];
        WritePage(stream, 0, 0, sequence++, [(byte)comment.Length], comment);
        WriteAudioPages(stream, new Random(42), audioLength, sequence);

        return stream.ToArray();
    }

    /// <summary>Writes audio pages of about 4 KB, made of packets of 200 bytes, as an encoder at a typical bitrate produces.</summary>
    private static void WriteAudioPages(Stream stream, Random random, int audioLength, uint sequence)
    {
        long granule = 0;
        var written = 0;
        while (written < audioLength)
        {
            var segmentTable = new byte[20];
            segmentTable.AsSpan().Fill(200);
            var data = new byte[segmentTable.Length * 200];
            random.NextBytes(data);
            written += data.Length;
            granule += 1024 * segmentTable.Length;
            WritePage(stream, written >= audioLength ? OggPage.HeaderTypeEndOfStream : (byte)0, granule, sequence++, segmentTable, data);
        }
    }

    private static void WritePage(Stream stream, byte headerType, long granulePosition, uint sequenceNumber, byte[] segmentTable, byte[] data)
    {
        new OggPage
        {
            HeaderType = headerType,
            GranulePosition = granulePosition,
            SerialNumber = SerialNumber,
            PageSequenceNumber = sequenceNumber,
            SegmentTable = segmentTable,
            Data = data,
        }.Write(stream);
    }
}
