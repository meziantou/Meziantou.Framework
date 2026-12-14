using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.PooledMemoryStreamBenchmarks;

/// <summary>Reads or writes a 256 KB stream with many small operations, as serializers do.</summary>
[MemoryDiagnoser]
public class SmallOperationsBenchmark : IDisposable
{
    private const int Length = 256 * 1024;

    private readonly PooledMemoryStream _stream = new();
    private readonly byte[] _source = [1, 2, 3, 4];

    [GlobalSetup]
    public void Setup()
    {
        for (var i = 0; i < Length; i++)
            _stream.WriteByte((byte)i);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _stream.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public int ReadByte()
    {
        _stream.Position = 0;
        var sum = 0;
        int value;
        while ((value = _stream.ReadByte()) >= 0)
            sum += value;

        return sum;
    }

    [Benchmark]
    public int Read4Bytes()
    {
        _stream.Position = 0;
        Span<byte> buffer = stackalloc byte[4];
        var sum = 0;
        while (_stream.Read(buffer) > 0)
            sum += buffer[0];

        return sum;
    }

    [Benchmark]
    public long Write4Bytes()
    {
        using var stream = new PooledMemoryStream();
        for (var i = 0; i < Length; i += 4)
            stream.Write(_source);

        return stream.Length;
    }

    [Benchmark]
    public long BinaryWriterInt32()
    {
        using var stream = new PooledMemoryStream();
        using var writer = new BinaryWriter(stream);
        for (var i = 0; i < Length; i += 4)
            writer.Write(i);

        return stream.Length;
    }
}
