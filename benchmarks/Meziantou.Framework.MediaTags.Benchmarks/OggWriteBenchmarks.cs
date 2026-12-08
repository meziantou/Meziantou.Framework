#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.MediaTags.Formats.Ogg;

namespace Meziantou.Framework.MediaTags.Benchmarks;

[MemoryDiagnoser]
public class OggWriteBenchmarks : IDisposable
{
    private const uint SerialNumber = 0x12345678;

    private readonly MediaTagInfo _tags = new() { Title = "Title", Artist = "Artist", Album = "Album" };
    private MemoryStream _input = new();
    private MemoryStream _output = new();

    [Params(4 * 1024 * 1024)]
    public int AudioLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _input = new MemoryStream(CreateOggVorbisFile(AudioLength));
        _output = new MemoryStream(capacity: (int)_input.Length * 2);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _input.Dispose();
        _output.Dispose();
    }

    [Benchmark]
    public MediaTagResult WriteTags()
    {
        _input.Position = 0;
        _output.SetLength(0);
        var result = MediaFile.WriteTags(_input, _output, _tags, MediaFormat.OggVorbis);
        if (!result.IsSuccess)
            throw new InvalidOperationException(result.ErrorMessage);

        return result;
    }

    /// <summary>Builds a single-stream Ogg Vorbis file: the three header packets, then audio pages of random data, as libvorbis lays them out.</summary>
    private static byte[] CreateOggVorbisFile(int audioLength)
    {
        var random = new Random(42);
        using var stream = new MemoryStream();
        uint sequence = 0;

        var identification = new byte[30];
        identification[0] = 0x01;
        "vorbis"u8.CopyTo(identification.AsSpan(1));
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

        // Audio pages of about 4 KB, made of packets of 200 bytes, as an encoder at a typical bitrate produces.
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

        return stream.ToArray();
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
