using System.Buffers;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Bencode.Benchmarks;

/// <summary>Writes a dictionary whose values alternate between integers and strings directly with <see cref="BencodeWriter"/>.</summary>
[MemoryDiagnoser]
public class WriterBenchmarks
{
    private const int EntryCount = 1000;

    private readonly ArrayBufferWriter<byte> _buffer = new(64 * 1024);
    private readonly string[] _keys = new string[EntryCount];
    private readonly string[] _values = new string[EntryCount];
    private readonly byte[][] _utf8Keys = new byte[EntryCount][];
    private readonly byte[][] _utf8Values = new byte[EntryCount][];
    private readonly long[] _integers = new long[EntryCount];

    [GlobalSetup]
    public void Setup()
    {
        for (var i = 0; i < EntryCount; i++)
        {
            _keys[i] = "key-" + i.ToString("D4", CultureInfo.InvariantCulture);
            _values[i] = "value-" + i.ToString(CultureInfo.InvariantCulture);
            _utf8Keys[i] = Encoding.UTF8.GetBytes(_keys[i]);
            _utf8Values[i] = Encoding.UTF8.GetBytes(_values[i]);
            _integers[i] = i * 1_234_567L;
        }
    }

    [Benchmark]
    public int WriteBytes()
    {
        _buffer.ResetWrittenCount();
        var writer = new BencodeWriter(_buffer);
        writer.WriteStartDictionary();
        for (var i = 0; i < EntryCount; i++)
        {
            writer.WriteKey(_utf8Keys[i]);
            if (i % 2 == 0)
            {
                writer.WriteInteger(_integers[i]);
            }
            else
            {
                writer.WriteString(_utf8Values[i].AsSpan());
            }
        }

        writer.WriteEndDictionary();
        writer.Complete();
        return _buffer.WrittenCount;
    }

    [Benchmark]
    public int WriteText()
    {
        _buffer.ResetWrittenCount();
        var writer = new BencodeWriter(_buffer);
        writer.WriteStartDictionary();
        for (var i = 0; i < EntryCount; i++)
        {
            writer.WriteUtf8Key(_keys[i]);
            if (i % 2 == 0)
            {
                writer.WriteInteger(_integers[i]);
            }
            else
            {
                writer.WriteUtf8String(_values[i]);
            }
        }

        writer.WriteEndDictionary();
        writer.Complete();
        return _buffer.WrittenCount;
    }
}
