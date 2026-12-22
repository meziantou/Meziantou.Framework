using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Csv.Benchmarks;

/// <summary>Reads and writes a file, with the default size of the buffers and with the one of the data in memory.</summary>
[MemoryDiagnoser]
public class FileBenchmark
{
    private static readonly CsvReaderOptions SmallBufferReaderOptions = new() { BufferSize = 16 * 1024 };
    private static readonly CsvWriterOptions SmallBufferWriterOptions = new() { BufferSize = 16 * 1024 };

    private string _directory = "";
    private string _inputPath = "";
    private string _outputPath = "";
    private string[][] _rows = [];

    [Params(100_000)]
    public int Rows { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _directory = Directory.CreateTempSubdirectory("csv-benchmark-").FullName;
        _inputPath = Path.Combine(_directory, "input.csv");
        _outputPath = Path.Combine(_directory, "output.csv");
        File.WriteAllBytes(_inputPath, BenchmarkData.CreateUtf8(Rows));
        _rows = [.. BenchmarkData.CreateRows(Rows).Select(row => new[] { row.Id.ToString(CultureInfo.InvariantCulture), row.Name!, row.Email!, row.Country!, row.Notes! })];
    }

    [GlobalCleanup]
    public void Cleanup() => Directory.Delete(_directory, recursive: true);

    [Benchmark(Baseline = true)]
    public long Utf16_Read()
    {
        using var reader = CsvReader.CreateFromFile(_inputPath);
        return Read(reader);
    }

    [Benchmark]
    public long Utf16_Read_SmallBuffer()
    {
        using var reader = CsvReader.CreateFromFile(_inputPath, options: SmallBufferReaderOptions);
        return Read(reader);
    }

    [Benchmark]
    public async Task<long> Utf16_ReadAsync()
    {
        await using var reader = CsvReader.CreateFromFile(_inputPath);
        while (await reader.ReadAsync())
        {
        }

        return reader.RowIndex;
    }

    [Benchmark]
    public long Utf8_Read()
    {
        using var reader = Utf8CsvReader.CreateFromFile(_inputPath);
        return Read(reader);
    }

    [Benchmark]
    public long Utf8_Read_SmallBuffer()
    {
        using var reader = Utf8CsvReader.CreateFromFile(_inputPath, SmallBufferReaderOptions);
        return Read(reader);
    }

    [Benchmark]
    public async Task<long> Utf8_ReadAsync()
    {
        await using var reader = Utf8CsvReader.CreateFromFile(_inputPath);
        while (await reader.ReadAsync())
        {
        }

        return reader.RowIndex;
    }

    [Benchmark]
    public void Utf16_Write()
    {
        using var writer = CsvWriter.CreateToFile(_outputPath);
        Write(writer);
    }

    [Benchmark]
    public void Utf16_Write_SmallBuffer()
    {
        using var writer = CsvWriter.CreateToFile(_outputPath, options: SmallBufferWriterOptions);
        Write(writer);
    }

    [Benchmark]
    public void Utf8_Write()
    {
        using var writer = Utf8CsvWriter.CreateToFile(_outputPath);
        Write(writer);
    }

    [Benchmark]
    public void Utf8_Write_SmallBuffer()
    {
        using var writer = Utf8CsvWriter.CreateToFile(_outputPath, SmallBufferWriterOptions);
        Write(writer);
    }

    private static long Read(CsvReader reader)
    {
        while (reader.Read())
        {
        }

        return reader.RowIndex;
    }

    private static long Read(Utf8CsvReader reader)
    {
        while (reader.Read())
        {
        }

        return reader.RowIndex;
    }

    private void Write(CsvWriter writer)
    {
        foreach (var row in _rows)
        {
            writer.WriteRow(row);
        }
    }

    private void Write(Utf8CsvWriter writer)
    {
        foreach (var row in _rows)
        {
            writer.WriteRow(row);
        }
    }
}
