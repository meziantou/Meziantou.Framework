using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Meziantou.Framework.Csv.Serialization;

namespace Meziantou.Framework.Csv.Fuzz;

#pragma warning disable MA0048 // File name must match type name: the context is declared with the model
#pragma warning disable CA1819 // The record covers the array converter

public enum FuzzKind
{
    None,
    First,
    Second,
}

/// <summary>The record of the serializer targets: one member per kind of converter.</summary>
public sealed class FuzzRecord
{
    public string? Text { get; set; }

    public int Number { get; set; }

    public double? Ratio { get; set; }

    public FuzzKind Kind { get; set; }

    public DateOnly? Date { get; set; }

    public bool Flag { get; set; }

    [CsvPropertyName("bytes")]
    public byte[]? Bytes { get; set; }
}

/// <summary>A record whose members have the same names, and whose callbacks change the record.</summary>
[StructLayout(LayoutKind.Auto)]
public record struct FuzzDuplicateNames : ICsvOnSerializing, ICsvOnDeserializing, ICsvOnDeserialized
{
    [SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "The record covers the fields")]
    public int Field;

    public int Value { get; set; }

    [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "The name collides with the other property")]
    public int value { get; set; }

    [CsvPropertyName("A")]
    public int First { get; set; }

    [CsvPropertyName("A")]
    public int Second { get; set; }

    [CsvIgnore]
    public bool IsDeserializing { get; set; }

    public void OnSerializing() => Value += 1000;

    public void OnDeserializing() => IsDeserializing = true;

    public void OnDeserialized() => Value -= IsDeserializing ? 1000 : 0;
}

[CsvSerializable(typeof(FuzzRecord))]
#pragma warning disable MFCSV007 // The duplicate names are the subject of the target
[CsvSerializable(typeof(FuzzDuplicateNames))]
#pragma warning restore MFCSV007
internal sealed partial class FuzzCsvContext : CsvSerializerContext
{
}
