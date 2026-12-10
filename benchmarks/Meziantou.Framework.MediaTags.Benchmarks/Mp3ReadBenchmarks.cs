#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.MediaTags.Benchmarks;

/// <summary>Reads the tags of MP3 files whose duration is computed by counting the frames, as without a Xing, Info or VBRI header.</summary>
[MemoryDiagnoser]
public class Mp3ReadBenchmarks
{
    private string _directory = "";
    private string _cbrPath = "";
    private string _junkPath = "";

    [GlobalSetup]
    public void Setup()
    {
        // A directory per run, so that runs at the same time do not share the files
        _directory = Directory.CreateTempSubdirectory("Meziantou.Framework.MediaTags.Benchmarks-").FullName;
        _cbrPath = Path.Combine(_directory, "cbr.mp3");
        _junkPath = Path.Combine(_directory, "junk.mp3");
        File.WriteAllBytes(_cbrPath, CreateCbrMp3(TimeSpan.FromMinutes(5), junkLength: 0));
        File.WriteAllBytes(_junkPath, CreateCbrMp3(TimeSpan.FromMinutes(5), junkLength: 32 * 1024));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Benchmark]
    public TimeSpan? ReadTags_Cbr() => Read(_cbrPath);

    [Benchmark]
    public TimeSpan? ReadTags_JunkBeforeFirstFrame() => Read(_junkPath);

    private static TimeSpan? Read(string path)
    {
        var result = MediaFile.ReadTags(path);
        if (!result.IsSuccess || result.Value.Duration is null)
            throw new InvalidOperationException("The duration is not computed");

        return result.Value.Duration;
    }

    /// <summary>
    /// Builds an MPEG-1 Layer III file at 128 kbps and 44.1 kHz behind an ID3v2.4 tag holding a title: frames of random
    /// data whose padding bit follows the bit rate, as LAME writes them, without a Xing header. <paramref name="junkLength"/>
    /// bytes of other data, which hold no sync byte, sit between the tag and the first frame.
    /// </summary>
    private static byte[] CreateCbrMp3(TimeSpan duration, int junkLength)
    {
        const int BitRate = 128_000;
        const int SampleRate = 44_100;
        var random = new Random(42);
        using var stream = new MemoryStream();

        byte[] title = [3, .. "Benchmark"u8];
        byte[] frame = [.. "TIT2"u8, 0, 0, 0, (byte)title.Length, 0, 0, .. title];
        byte[] tagHeader = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)frame.Length];
        stream.Write(tagHeader);
        stream.Write(frame);

        var junk = new byte[junkLength];
        random.NextBytes(junk);
        junk.AsSpan().Replace((byte)0xFF, (byte)0xFE);
        stream.Write(junk);

        var frameCount = (int)(duration.TotalSeconds * SampleRate / 1152);
        var remainder = 0;
        var data = new byte[418];
        for (var i = 0; i < frameCount; i++)
        {
            remainder += (144 * BitRate) % SampleRate;
            var padding = remainder >= SampleRate;
            if (padding)
                remainder -= SampleRate;

            var length = (144 * BitRate / SampleRate) + (padding ? 1 : 0);
            random.NextBytes(data);
            data[0] = 0xFF;
            data[1] = 0xFB;
            data[2] = (byte)(padding ? 0x92 : 0x90);
            data[3] = 0x64;
            stream.Write(data, 0, length);
        }

        return stream.ToArray();
    }
}
