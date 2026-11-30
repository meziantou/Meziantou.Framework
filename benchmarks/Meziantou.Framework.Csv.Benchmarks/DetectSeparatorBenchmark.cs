using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Csv.Benchmarks;

/// <summary>Reads a long first record in reads of several sizes, with the detection of the separator and with an explicit separator.</summary>
[MemoryDiagnoser]
public class DetectSeparatorBenchmark
{
    private string _text = "";

    [Params(10_000, 60_000)]
    public int Length { get; set; }

    [Params(1, 16, 4096)]
    public int ChunkSize { get; set; }

    [GlobalSetup]
    public void Setup() => _text = new string('x', Length) + "\n";

    [Benchmark(Baseline = true)]
    public bool ExplicitSeparator() => Read(CsvReaderOptions.DefaultSeparator);

    [Benchmark]
    public bool DetectSeparator() => Read(separator: null);

    private bool Read(char? separator)
    {
        using var textReader = new ChunkedStringReader(_text, ChunkSize);
        using var reader = CsvReader.Create(textReader, new CsvReaderOptions { HasHeaderRow = false, Separator = separator, BufferSize = 65_536 });
        return reader.Read();
    }

    private sealed class ChunkedStringReader(string text, int chunkSize) : StringReader(text)
    {
        public override int Read(Span<char> buffer) => base.Read(buffer[..Math.Min(buffer.Length, chunkSize)]);
    }
}
