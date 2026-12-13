using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.ByteSizeBenchmarks;

[MemoryDiagnoser]
public class FormatBenchmark
{
    private readonly ByteSize _size = new(1_234_567_890);
    private readonly char[] _chars = new char[64];
    private readonly byte[] _bytes = new byte[64];

    [Benchmark]
    public string Default() => _size.ToString(CultureInfo.InvariantCulture);

    [Benchmark]
    public string Precision() => _size.ToString("MB2", CultureInfo.InvariantCulture);

    [Benchmark]
    public string Unit() => _size.ToString(ByteSizeUnit.KiloByte, CultureInfo.InvariantCulture);

    [Benchmark]
    public bool TryFormatUtf16() => _size.TryFormat(_chars, out _, "GiB2", CultureInfo.InvariantCulture);

    [Benchmark]
    public bool TryFormatUtf8() => _size.TryFormat(_bytes, out _, "GiB2", CultureInfo.InvariantCulture);

    [Benchmark]
    public string Interpolation() => $"{_size:MB1}";
}
