using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.PooledMemoryStreamBenchmarks;

/// <summary>
/// The whole life of a stream: create it, write the data in chunks, read it back (or get the buffer after each write), and
/// dispose it.
/// </summary>
[MemoryDiagnoser]
public class StreamLifetimeBenchmark
{
    private readonly byte[] _data = CreateData(20 * 1024 * 1024);
    private readonly byte[] _readBuffer = new byte[1024 * 1024];
    private readonly byte[] _text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Crème brûlée à la française, 日本語のテキスト. ", 128)));

    [Benchmark]
    public long WriteRead_1KB_OneWrite() => WriteRead(_data, 1024, 1024);

    [Benchmark]
    public long WriteRead_1KB_ByteByByte() => WriteRead(_data, 1024, 1);

    [Benchmark]
    public long WriteRead_1MB_4KBChunks() => WriteRead(_data, 1024 * 1024, 4096);

    [Benchmark]
    public long WriteRead_1MB_1000ByteChunks() => WriteRead(_data, 1024 * 1024, 1000);

    [Benchmark]
    public long WriteRead_20MB_80KBChunks() => WriteRead(_data, 20 * 1024 * 1024, 80 * 1024);

    [Benchmark]
    public long WriteRead_Text_7ByteChunks() => WriteRead(_text, _text.Length, 7);

    [Benchmark]
    public long TryGetBuffer_1KB_OneWrite() => WriteTryGetBuffer(_data, 1024, 1024, 1024);

    [Benchmark]
    public long TryGetBuffer_1MB_4KBChunks() => WriteTryGetBuffer(_data, 1024 * 1024, 4096, 4096);

    [Benchmark]
    public long TryGetBuffer_20MB_1MBChunks() => WriteTryGetBuffer(_data, 20 * 1024 * 1024, 1024 * 1024, 1024 * 1024);

    [Benchmark]
    public long TryGetBuffer_Text_7ByteChunks_Every100Bytes() => WriteTryGetBuffer(_text, _text.Length, 7, 100);

    private long WriteRead(byte[] data, int length, int chunkLength)
    {
        using var stream = new PooledMemoryStream();
        for (var i = 0; i < length; i += chunkLength)
            stream.Write(data.AsSpan(i, Math.Min(chunkLength, length - i)));

        stream.Position = 0;
        var buffer = _readBuffer.AsSpan(0, chunkLength);
        var result = 0L;
        int read;
        while ((read = stream.Read(buffer)) > 0)
            result += read + buffer[0];

        return result;
    }

    private static long WriteTryGetBuffer(byte[] data, int length, int chunkLength, int bufferInterval)
    {
        using var stream = new PooledMemoryStream();
        var result = 0L;
        var nextBuffer = bufferInterval;
        for (var i = 0; i < length; i += chunkLength)
        {
            stream.Write(data.AsSpan(i, Math.Min(chunkLength, length - i)));
            if (stream.Length >= nextBuffer && stream.TryGetBuffer(out var buffer))
            {
                result += buffer.Count + buffer.Array![0];
                nextBuffer += bufferInterval;
            }
        }

        return result;
    }

    private static byte[] CreateData(int length)
    {
        var result = new byte[length];
        for (var i = 0; i < result.Length; i++)
            result[i] = (byte)(i * 31);

        return result;
    }
}
