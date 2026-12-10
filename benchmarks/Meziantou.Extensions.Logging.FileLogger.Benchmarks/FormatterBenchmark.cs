using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.Extensions.Logging.FileLogger.Benchmarks;

/// <summary>Formats one log entry, like the provider does for each message, with the default options.</summary>
[MemoryDiagnoser]
public class FormatterBenchmark : IDisposable
{
    private static readonly DateTimeOffset Timestamp = new(2024, 1, 2, 3, 4, 5, 678, TimeSpan.Zero);

    private readonly FileLoggerOptions _options = new();
    private readonly CountingTextWriter _textWriter = new();
    private LogEntry<KeyValuePair<string, object?>[]> _logEntry;

    [Params(50, 6000)]
    public int MessageLength { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var text = new string('a', MessageLength);
        var message = "Processed order 12345 for 42: " + text;
        KeyValuePair<string, object?>[] state =
        [
            new("OrderId", 12345),
            new("CustomerId", 42),
            new("Text", text),
            new("{OriginalFormat}", "Processed order {OrderId} for {CustomerId}: {Text}"),
        ];
        _logEntry = new LogEntry<KeyValuePair<string, object?>[]>(LogLevel.Information, "Sample.Category", new EventId(1), state, exception: null, (_, _) => message);
    }

    [Benchmark]
    public long Json()
    {
        JsonFileFormatter.Instance.Write(in _logEntry, Timestamp, _options, scopeProvider: null, _textWriter);
        return _textWriter.Count;
    }

    [Benchmark]
    public long Simple()
    {
        SimpleFileFormatter.Instance.Write(in _logEntry, Timestamp, _options, scopeProvider: null, _textWriter);
        return _textWriter.Count;
    }

    public void Dispose() => _textWriter.Dispose();

    private sealed class CountingTextWriter : TextWriter
    {
        public long Count { get; private set; }

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => Count++;

        public override void Write(string? value) => Count += value?.Length ?? 0;

        public override void Write(char[] buffer, int index, int count) => Count += count;

        public override void Write(ReadOnlySpan<char> buffer) => Count += buffer.Length;
    }
}
