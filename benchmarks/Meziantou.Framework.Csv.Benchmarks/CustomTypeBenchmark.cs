using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Csv.Serialization;

namespace Meziantou.Framework.Csv.Benchmarks;

#pragma warning disable MA0048 // File name must match type name

/// <summary>Reads and writes UTF-8 records whose values have a custom type that parses and formats UTF-8, with the generated metadata.</summary>
[MemoryDiagnoser]
public class CustomTypeBenchmark
{
    private List<CustomTypeRow> _rows = [];
    private byte[] _utf8 = [];

    [Params(10_000, 100_000)]
    public int Rows { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _rows = [.. Enumerable.Range(0, Rows).Select(i => new CustomTypeRow { First = new CustomValue(i), Second = new CustomValue(i * 3), Third = i % 2 == 0 ? new CustomValue(i) : null })];
        _utf8 = CsvSerializer.SerializeToUtf8Bytes(_rows, CustomTypeCsvContext.Default.CustomTypeRow);
    }

    [Benchmark]
    public int Deserialize_Utf8() => CsvSerializer.Deserialize(_utf8.AsMemory(), CustomTypeCsvContext.Default.CustomTypeRow).Count;

    [Benchmark]
    public int Serialize_Utf8() => CsvSerializer.SerializeToUtf8Bytes(_rows, CustomTypeCsvContext.Default.CustomTypeRow).Length;
}

public sealed class CustomTypeRow
{
    public CustomValue First { get; set; }

    public CustomValue Second { get; set; }

    public CustomValue? Third { get; set; }
}

public readonly record struct CustomValue(int Value) : ISpanParsable<CustomValue>, ISpanFormattable, IUtf8SpanParsable<CustomValue>, IUtf8SpanFormattable
{
    public static CustomValue Parse(string s, IFormatProvider? provider) => new(int.Parse(s, provider));

    public static CustomValue Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => new(int.Parse(s, provider));

    public static CustomValue Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => new(int.Parse(utf8Text, provider));

    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out CustomValue result) => TryParse(s.AsSpan(), provider, out result);

    public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out CustomValue result)
    {
        var success = int.TryParse(s, provider, out var value);
        result = new(value);
        return success;
    }

    public static bool TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out CustomValue result)
    {
        var success = int.TryParse(utf8Text, provider, out var value);
        result = new(value);
        return success;
    }

    public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);

    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);

    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(utf8Destination, out bytesWritten, format, provider);
}

[CsvSerializable(typeof(CustomTypeRow))]
internal sealed partial class CustomTypeCsvContext : CsvSerializerContext
{
}
