using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.MediaTags.Benchmarks;

[MemoryDiagnoser]
public class OggWriteBenchmarks : IDisposable
{
    private readonly MediaTagInfo _tags = new() { Title = "Title", Artist = "Artist", Album = "Album" };
    private MemoryStream _input = new();
    private MemoryStream _output = new();

    [Params(4 * 1024 * 1024)]
    public int AudioLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _input = new MemoryStream(OggBenchmarkFiles.CreateVorbis(AudioLength));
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
}
