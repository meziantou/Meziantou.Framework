using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.MediaTags.Benchmarks;

/// <summary>Reads the tags of Ogg files with a small comment packet, where finding the last page of the file dominates.</summary>
[MemoryDiagnoser]
public class OggReadBenchmarks : IDisposable
{
    private MemoryStream _vorbis = new();
    private MemoryStream _opus = new();

    [Params(4 * 1024 * 1024)]
    public int AudioLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var tags = new MediaTagInfo { Title = "Title", Artist = "Artist", Album = "Album" };
        _vorbis = BenchmarkTags.Write(OggBenchmarkFiles.CreateVorbis(AudioLength), tags, MediaFormat.OggVorbis);
        _opus = BenchmarkTags.Write(OggBenchmarkFiles.CreateOpus(AudioLength), tags, MediaFormat.OggOpus);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _vorbis.Dispose();
        _opus.Dispose();
    }

    [Benchmark]
    public MediaTagInfo ReadTags_Vorbis() => BenchmarkTags.Read(_vorbis, MediaFormat.OggVorbis);

    [Benchmark]
    public MediaTagInfo ReadTags_Opus() => BenchmarkTags.Read(_opus, MediaFormat.OggOpus);
}
