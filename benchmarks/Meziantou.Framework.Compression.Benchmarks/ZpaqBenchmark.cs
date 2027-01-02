using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Compression.Benchmarks;

[MemoryDiagnoser]
public class ZpaqBenchmark : IDisposable
{
    private byte[] _data = [];
    private byte[] _compressed = [];
    private MemoryStream _output = new();

    [Params(DataKind.Text, DataKind.Binary)]
    public DataKind Kind { get; set; }

    [Params(1, 2, 3, 4)]
    public int Level { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = BenchmarkData.Create(Kind);
        _compressed = CompressCore();
        _output = new MemoryStream(_data.Length * 2);
    }

    [Benchmark]
    public long Decompress()
    {
        using var archive = new ZpaqArchive(new MemoryStream(_compressed));
        using var stream = archive.Entries[0].Open();
        _output.Position = 0;
        stream.CopyTo(_output);
        return _output.Position;
    }

    [Benchmark]
    public int Compress() => CompressCore().Length;

    private byte[] CompressCore()
    {
        var output = new MemoryStream();
        using (var archive = new ZpaqArchive(output, ZpaqArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZpaqCompressionOptions { Level = Level }))
        {
            using var stream = archive.CreateEntry("data.bin").Open();
            stream.Write(_data);
        }

        return output.ToArray();
    }

    public void Dispose() => _output.Dispose();
}
