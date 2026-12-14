using System.IO.Compression;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Compression.Benchmarks;

/// <summary>Compresses inputs much smaller than a block: the cost of creating the encoder is visible.</summary>
[MemoryDiagnoser]
public class BZip2SmallInputBenchmark : IDisposable
{
    private readonly MemoryStream _output = new();
    private byte[] _data = [];

    [Params(4 * 1024, 64 * 1024)]
    public int Length { get; set; }

    [GlobalSetup]
    public void Setup() => _data = BenchmarkData.Create(DataKind.Text)[..Length];

    [Benchmark]
    public long Compress()
    {
        _output.Position = 0;
        using (var stream = new BZip2Stream(_output, CompressionMode.Compress, leaveOpen: true))
        {
            stream.Write(_data);
        }

        return _output.Position;
    }

    public void Dispose() => _output.Dispose();
}
