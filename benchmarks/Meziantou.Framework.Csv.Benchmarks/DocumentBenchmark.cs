using System.Buffers;
using System.Text;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Csv.Benchmarks;

#pragma warning disable MA0048 // File name must match type name

/// <summary>The values of the documents of <see cref="DocumentBenchmark"/>. The documents have 5,000 rows of 10 values, unless stated.</summary>
public enum CsvDocument
{
    /// <summary>Short ASCII values without quotes.</summary>
    Ascii,

    /// <summary>Values that are not ASCII, without quotes.</summary>
    NonAscii,

    Empty,

    /// <summary>Values with spaces at their start or at their end, and single spaces.</summary>
    Spaces,

    /// <summary>Rows of 1 to 10 values.</summary>
    DifferentLengths,

    /// <summary>100 rows of 1,000 values.</summary>
    Wide,

    /// <summary>10 rows of 16,000 values.</summary>
    VeryWide,

    /// <summary>100 rows of 5 values of 20,000 characters.</summary>
    LongValues,

    /// <summary>Values with quotes, separators and line terminators.</summary>
    Special,

    /// <summary>Values with quotes and line terminators that are not ASCII.</summary>
    NonAsciiSpecial,

    /// <summary>500 rows of values made of 100 quotes.</summary>
    Quotes,

    /// <summary>100 rows of 5 quoted values of 20,000 characters, with one quote.</summary>
    LongQuotedValues,
}

/// <summary>Reads and writes documents whose values take the different paths of the reader and of the writer.</summary>
[MemoryDiagnoser]
public class DocumentBenchmark
{
    private static readonly CsvReaderOptions ReaderOptions = new() { HasHeaderRow = false };

    private string[][] _rows = [];
    private string _text = "";
    private byte[] _utf8 = [];

    [ParamsAllValues]
    public CsvDocument Document { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _rows = CreateRows(Document);
        using var output = new StringWriter();
        using (var writer = CsvWriter.Create(output, leaveOpen: true))
        {
            foreach (var row in _rows)
            {
                writer.WriteRow(row);
            }
        }

        _text = output.ToString();
        _utf8 = Encoding.UTF8.GetBytes(_text);
    }

    [Benchmark]
    public int Read_Utf16_Spans()
    {
        var length = 0;
        using var reader = CsvReader.CreateFromString(_text, ReaderOptions);
        while (reader.Read())
        {
            var record = reader.Current;
            for (var i = 0; i < record.ColumnCount; i++)
            {
                length += record[i].Span.Length;
            }
        }

        return length;
    }

    [Benchmark]
    public int Read_Utf8_Spans()
    {
        var length = 0;
        using var reader = Utf8CsvReader.Create(_utf8, ReaderOptions);
        while (reader.Read())
        {
            var record = reader.Current;
            for (var i = 0; i < record.ColumnCount; i++)
            {
                length += record[i].Utf8Span.Length;
            }
        }

        return length;
    }

    [Benchmark]
    public int Read_Utf16_Strings()
    {
        var count = 0;
        using var reader = CsvReader.CreateFromString(_text, ReaderOptions);
        while (reader.Read())
        {
            count += reader.Current.ToStringArray().Length;
        }

        return count;
    }

    [Benchmark]
    public int Read_Utf8_Strings()
    {
        var count = 0;
        using var reader = Utf8CsvReader.Create(_utf8, ReaderOptions);
        while (reader.Read())
        {
            count += reader.Current.ToStringArray().Length;
        }

        return count;
    }

    [Benchmark]
    public int Write_Utf16()
    {
        using var output = new StringWriter();
        using (var writer = CsvWriter.Create(output, leaveOpen: true))
        {
            foreach (var row in _rows)
            {
                writer.WriteRow(row);
            }
        }

        return output.GetStringBuilder().Length;
    }

    [Benchmark]
    public int Write_Utf8()
    {
        var output = new ArrayBufferWriter<byte>();
        using (var writer = Utf8CsvWriter.Create(output))
        {
            foreach (var row in _rows)
            {
                writer.WriteRow(row);
            }
        }

        return output.WrittenCount;
    }

    private static string[][] CreateRows(CsvDocument document)
    {
        string[] nonAscii = ["été", "日本語", "Österreich", "😀", "naïve café"];
        string[] special = ["a \"quoted\" value", "a,b", "line 1\nline 2\nline 3", "\""];
        string[] nonAsciiSpecial = ["« 日本 », \"été\"", "😀\n😀"];
        return document switch
        {
            CsvDocument.Ascii => Create(5000, 10, (row, column) => (column % 4) switch { 0 => Format(row), 1 => "value" + Format(column), 2 => "John Smith", _ => "2026-01-" + Format(10 + (row % 20)) }),
            CsvDocument.NonAscii => Create(5000, 10, (row, column) => nonAscii[(row + column) % nonAscii.Length]),
            CsvDocument.Empty => Create(5000, 10, (_, _) => ""),
            CsvDocument.Spaces => Create(5000, 10, (row, column) => (column % 3) switch { 0 => "  a", 1 => "b" + Format(row % 100) + "  ", _ => " " }),
            CsvDocument.DifferentLengths => [.. Enumerable.Range(0, 5000).Select(row => Enumerable.Range(0, 1 + (row % 10)).Select(column => "v" + Format(row * column % 1000)).ToArray())],
            CsvDocument.Wide => Create(100, 1000, (row, column) => "v" + Format(row * column % 10_000)),
            CsvDocument.VeryWide => Create(10, 16_000, (_, column) => Format(column % 1000)),
            CsvDocument.LongValues => Create(100, 5, (row, column) => CreateLongValue(row + column)),
            CsvDocument.Special => Create(5000, 10, (row, column) => special[(row + column) % special.Length]),
            CsvDocument.NonAsciiSpecial => Create(5000, 10, (row, column) => nonAsciiSpecial[(row + column) % nonAsciiSpecial.Length]),
            CsvDocument.Quotes => Create(500, 10, (_, _) => new string('"', 100)),
            CsvDocument.LongQuotedValues => Create(100, 5, (row, column) => "\"" + CreateLongValue(row + column)),
            _ => throw new ArgumentOutOfRangeException(nameof(document)),
        };

        static string[][] Create(int rowCount, int columnCount, Func<int, int, string> createValue)
            => [.. Enumerable.Range(0, rowCount).Select(row => Enumerable.Range(0, columnCount).Select(column => createValue(row, column)).ToArray())];

        static string CreateLongValue(int seed) => string.Create(20_000, seed, (span, state) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = i % 8 is 7 ? ' ' : (char)('a' + ((i + state) % 26));
            }
        });

        static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
