using System.Diagnostics.CodeAnalysis;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Benchmarks;

/// <summary>Base64 of an attachment, compared with the scalar implementation it replaced (the baseline of each category).</summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class Base64Benchmarks
{
    private byte[] _binary = [];
    private byte[] _base64 = [];

    [Params(1024, 64 * 1024, 1024 * 1024)]
    public int Size { get; set; }

    [GlobalSetup]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Setup()
    {
        // Random bytes, in lines of 76 characters as mail clients write them
        _binary = new byte[Size];
        new Random(42).NextBytes(_binary);
        _base64 = MimeEncodingReference.EncodeBase64(_binary);
    }

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Decode")]
    public byte[] Decode_Scalar() => MimeEncodingReference.DecodeBase64(_base64);

    [Benchmark]
    [BenchmarkCategory("Decode")]
    public byte[] Decode() => MimeEncoding.DecodeBase64(_base64);

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Encode")]
    public byte[] Encode_Scalar() => MimeEncodingReference.EncodeBase64(_binary);

    [Benchmark]
    [BenchmarkCategory("Encode")]
    public byte[] Encode() => MimeEncoding.EncodeBase64(_binary);
}
