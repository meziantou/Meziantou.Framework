using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Rar;

namespace Meziantou.Framework.Compression.Benchmarks;

/// <summary>The x86 branch filters of 7z and xz (BCJ) and of RAR (E8, E8E9), on the code of an executable.</summary>
public class BranchFilterBenchmark
{
    private byte[] _data = [];
    private byte[] _buffer = [];

    [GlobalSetup]
    public void Setup()
    {
        _data = BenchmarkData.Create(DataKind.Executable);
        _buffer = new byte[_data.Length * 2];
    }

    [Benchmark]
    public int X86Encode() => ConvertX86(isEncoder: true);

    [Benchmark]
    public int X86Decode() => ConvertX86(isEncoder: false);

    [Benchmark]
    [Arguments(false)]
    [Arguments(true)]
    public int RarE8(bool e9)
    {
        _data.CopyTo(_buffer, 0);
        var filter = new RarFilter { Type = e9 ? RarFilterType.E8E9 : RarFilterType.E8, Length = _data.Length };
        return filter.Apply(_buffer, fileOffset: 0, rar5: true);
    }

    private int ConvertX86(bool isEncoder)
    {
        _data.CopyTo(_buffer, 0);
        var filter = new BranchFilter(BranchFilterKind.X86, startOffset: 0, isEncoder);
        return filter.Convert(_buffer.AsSpan(0, _data.Length));
    }
}
