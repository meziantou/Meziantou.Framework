using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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

/// <summary>A value that has no built-in converter.</summary>
public readonly record struct FuzzOpaque(int Value);

public sealed class FuzzOpaqueConverter : CsvConverter<FuzzOpaque>
{
    public override FuzzOpaque Read(ReadOnlySpan<char> value, CsvConverterContext context) => new(int.Parse(value, CultureInfo.InvariantCulture));

    public override bool TryFormat(FuzzOpaque value, Span<char> destination, out int charsWritten, CsvConverterContext context) => value.Value.TryFormat(destination, out charsWritten, default, CultureInfo.InvariantCulture);
}

public sealed class FuzzNullableOpaqueConverter : CsvConverter<FuzzOpaque?>
{
    public override FuzzOpaque? Read(ReadOnlySpan<char> value, CsvConverterContext context) => new FuzzOpaque(int.Parse(value[1..], CultureInfo.InvariantCulture));

    public override bool TryFormat(FuzzOpaque? value, Span<char> destination, out int charsWritten, CsvConverterContext context) => destination.TryWrite(CultureInfo.InvariantCulture, $"#{value!.Value.Value}", out charsWritten);
}

/// <summary>The base type of <see cref="FuzzDerivedRecord"/>, whose members have the attributes of the overridden members.</summary>
public abstract class FuzzBaseRecord
{
    [CsvPropertyOrder(-1)]
    [CsvPropertyName("A-text")]
    public virtual string? Text { get; set; }

    [CsvConverter(typeof(FuzzNullableOpaqueConverter))]
    public virtual FuzzOpaque? Opaque { get; set; }

    [CsvFormat("0.00")]
    public virtual decimal Amount { get; set; }

    public virtual string? Secret { get; set; }
}

/// <summary>A record that overrides members and whose constructor parameters only differ by case.</summary>
[SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "The names only differ by case")]
public sealed class FuzzDerivedRecord(int A, int a) : FuzzBaseRecord
{
    [CsvColumnIndex(7)]
    public int A { get; } = A;

    public int a { get; } = a;

    // The type of the member has a converter only when the options give one: the nullable type or its underlying type
#pragma warning disable MFCSV010
    public FuzzOpaque? Converted => Opaque;
#pragma warning restore MFCSV010

    public override string? Text { get; set; }

    public override FuzzOpaque? Opaque { get; set; }

    public override decimal Amount { get; set; }

    [CsvIgnore]
    public override string? Secret { get; set; }
}

[CsvSerializable(typeof(FuzzRecord))]
[CsvSerializable(typeof(FuzzDerivedRecord))]
#pragma warning disable MFCSV007 // The duplicate names are the subject of the target
[CsvSerializable(typeof(FuzzDuplicateNames))]
#pragma warning restore MFCSV007
internal sealed partial class FuzzCsvContext : CsvSerializerContext
{
}
