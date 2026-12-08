#pragma warning disable CA5394 // The data of the benchmarks is not security sensitive
using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.ProcessWrapperBenchmarks;

/// <summary>Feeds the output of a process, in the 4096-byte chunks the stream pumps read, to each output target.</summary>
[MemoryDiagnoser]
public class OutputTargetBenchmarks
{
    private const int ChunkSize = 4096;

    private byte[] _output = [];

    [GlobalSetup]
    public void Setup()
    {
        // About 1.8 MB of lines of various lengths, mostly LF-terminated with some CRLF, like the output of a build
        var random = new Random(42);
        var sb = new StringBuilder();
        var lineIndex = 0;
        while (sb.Length < 1_800_000)
        {
            sb.Append('[').Append(lineIndex.ToString("D6", CultureInfo.InvariantCulture)).Append("] ");
            var length = random.Next(0, 120);
            for (var i = 0; i < length; i++)
            {
                sb.Append((char)('a' + random.Next(0, 26)));
            }

            sb.Append(lineIndex % 4 == 0 ? "\r\n" : "\n");
            lineIndex++;
        }

        _output = Encoding.UTF8.GetBytes(sb.ToString());
    }

    [Benchmark]
    public int TextDelegate()
    {
        var count = 0;
        var target = OutputTarget.ToTextDelegate(line => count += line.Length);
        Feed(target);
        return count;
    }

    [Benchmark]
    public void TextWriter()
    {
        Feed(OutputTarget.ToTextWriter(System.IO.TextWriter.Null));
    }

    [Benchmark]
    public int ProcessOutputCollection()
    {
        var collection = new ProcessOutputCollection();
        Feed(OutputTarget.ToProcessOutputCollection(collection));
        return collection.Count;
    }

    [Benchmark]
    public int StringBuilder()
    {
        var sb = new StringBuilder();
        Feed(OutputTarget.ToStringBuilder(sb));
        return sb.Length;
    }

    private void Feed(OutputTarget target)
    {
        var output = _output.AsSpan();
        while (!output.IsEmpty)
        {
            var chunk = output[..Math.Min(ChunkSize, output.Length)];
            target.Write(chunk);
            output = output[chunk.Length..];
        }

        target.NotifyProcessCompleted();
    }
}
