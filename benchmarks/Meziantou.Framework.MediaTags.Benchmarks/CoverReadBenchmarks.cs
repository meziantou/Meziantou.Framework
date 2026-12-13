#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.MediaTags.Benchmarks;

/// <summary>Reads the tags of files that hold a large cover.</summary>
[MemoryDiagnoser]
public class CoverReadBenchmarks : IDisposable
{
    private MemoryStream _flac = new();
    private MemoryStream _vorbis = new();
    private MemoryStream _opus = new();

    [Params(500 * 1024)]
    public int CoverLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var cover = new byte[CoverLength];
        new Random(42).NextBytes(cover);
        var tags = new MediaTagInfo { Title = "Title", Artist = "Artist", Album = "Album" };
        tags.Pictures.Add(new MediaPicture { PictureType = MediaPictureType.FrontCover, MimeType = "image/jpeg", Data = cover });

        _flac = BenchmarkTags.Write(CreateFlac(), tags, MediaFormat.Flac);
        _vorbis = BenchmarkTags.Write(OggBenchmarkFiles.CreateVorbis(audioLength: 256 * 1024), tags, MediaFormat.OggVorbis);
        _opus = BenchmarkTags.Write(OggBenchmarkFiles.CreateOpus(audioLength: 256 * 1024), tags, MediaFormat.OggOpus);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _flac.Dispose();
        _vorbis.Dispose();
        _opus.Dispose();
    }

    [Benchmark]
    public MediaTagInfo ReadTags_Flac() => BenchmarkTags.Read(_flac, MediaFormat.Flac);

    [Benchmark]
    public MediaTagInfo ReadTags_Vorbis() => BenchmarkTags.Read(_vorbis, MediaFormat.OggVorbis);

    [Benchmark]
    public MediaTagInfo ReadTags_Opus() => BenchmarkTags.Read(_opus, MediaFormat.OggOpus);

    /// <summary>Builds a FLAC file made of an empty STREAMINFO block, which is the last one, and the start of a frame.</summary>
    private static byte[] CreateFlac() => [.. "fLaC"u8, 0x80, 0, 0, 34, .. new byte[34], 0xFF, 0xF8, 0, 0];
}
