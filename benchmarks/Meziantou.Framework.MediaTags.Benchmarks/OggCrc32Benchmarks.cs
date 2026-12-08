#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Benchmarks;

[MemoryDiagnoser]
public class OggCrc32Benchmarks
{
    private byte[] _data = [];

    [Params(64 * 1024, 4 * 1024 * 1024)]
    public int Length { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = new byte[Length];
        new Random(42).NextBytes(_data);
    }

    [Benchmark]
    public uint Compute() => OggCrc32.Compute(_data);
}
