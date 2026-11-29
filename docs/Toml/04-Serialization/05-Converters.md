---
title: Custom converters
description: Convert a type your own way with TomlConverter, register converters, and write enums as names.
---

A converter reads and writes one type. Write one for a type the serializer does not support, or to change how a
supported type is written.

## Write a converter

Derive from [TomlConverter\<T\>](cref:Meziantou.Framework.Toml.Serialization.TomlConverter{T}) and implement [Read](cref:Meziantou.Framework.Toml.Serialization.TomlConverter{T}.Read) and [Write](cref:Meziantou.Framework.Toml.Serialization.TomlConverter{T}.Write):

<!-- ref:../../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlConverter_Create;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class UpperCaseStringConverter : TomlConverter<string>
{
    public override string Read(TomlReader reader) => reader.GetString().ToUpperInvariant();

    public override void Write(TomlWriter writer, string value) => writer.WriteStringValue(value.ToUpperInvariant());
}
```
<!-- endref -->

For open generic types, or types chosen at runtime, derive from [TomlConverterFactory](cref:Meziantou.Framework.Toml.Serialization.TomlConverterFactory), which creates the converter of
each type. The converter types are in the [Meziantou.Framework.Toml.Serialization](cref:Meziantou.Framework.Toml.Serialization) namespace.

## Register a converter

Add the converter to the options:

<!-- ref:../../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlConverter_Register;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new TomlSerializerOptions { Converters = [new UpperCaseStringConverter()] };

var toml = TomlSerializer.Serialize(new ServerConfig(), options);
Assert.Equal("Host = \"LOCALHOST\"\nPort = 8080\n", toml);
```
<!-- endref -->

Or apply it to a type or a member with `[TomlConverter(typeof(...))]`, which also accepts a converter factory. With the
source generator, list it on the context:

<!-- ref:../../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlConverter_Context;format=md-fenced-code-block;dedent=true -->
```csharp
[TomlSourceGenerationOptions(Converters = [typeof(UpperCaseStringConverter)])]
[TomlSerializable(typeof(ServerConfig))]
internal sealed partial class ConverterContext : TomlSerializerContext;
```
<!-- endref -->

- The converters of the options win over the built-in converters.
- A converter for `T` on a member also converts a `T?` member, like in `System.Text.Json`.
- The converters listed on a context are chosen when building, so a converter factory listed there is not used
  (warning `MFTOML012`). Apply [\[TomlConverter\]](cref:Meziantou.Framework.Toml.Serialization.TomlConverterAttribute) to the type or the member instead.
- With the source generator, the converter type must be accessible from the context: public, or internal to the same
  assembly.

## Read and write values

[TomlReader](cref:Meziantou.Framework.Toml.Serialization.TomlReader) exposes [Read](cref:Meziantou.Framework.Toml.Serialization.TomlReader.Read), [Skip](cref:Meziantou.Framework.Toml.Serialization.TomlReader.Skip), [GetString](cref:Meziantou.Framework.Toml.Serialization.TomlReader.GetString), [GetInt64](cref:Meziantou.Framework.Toml.Serialization.TomlReader.GetInt64), [GetDouble](cref:Meziantou.Framework.Toml.Serialization.TomlReader.GetDouble), [GetDecimal](cref:Meziantou.Framework.Toml.Serialization.TomlReader.GetDecimal), [GetBoolean](cref:Meziantou.Framework.Toml.Serialization.TomlReader.GetBoolean),
[GetTomlDateTime](cref:Meziantou.Framework.Toml.Serialization.TomlReader.GetTomlDateTime), [GetRawText](cref:Meziantou.Framework.Toml.Serialization.TomlReader.GetRawText) and [PropertyNameEquals](cref:Meziantou.Framework.Toml.Serialization.TomlReader.PropertyNameEquals). [TomlWriter](cref:Meziantou.Framework.Toml.Serialization.TomlWriter) exposes [WritePropertyName](cref:Meziantou.Framework.Toml.Serialization.TomlWriter.WritePropertyName), the `Write...Value`
methods, and the start and end methods of tables, inline tables, arrays and arrays of tables.

A converter either reads its whole value and then calls [Read](cref:Meziantou.Framework.Toml.Serialization.TomlReader.Read) once more to move to the token that follows it, or does
not move the reader at all, as in the example above, and the value is skipped for it. A converter that stops inside its
value, or reads past it, is a configuration error, which [TryDeserialize](cref:Meziantou.Framework.Toml.TomlSerializer.TryDeserialize) throws too.

TOML lets a document define a table in several places: an array of tables can continue after another table, and dotted
keys can extend a table later in the file. [TomlReader](cref:Meziantou.Framework.Toml.Serialization.TomlReader) parses the whole document on the first [Read](cref:Meziantou.Framework.Toml.Serialization.TomlReader.Read), so it reports
syntax errors before any value is created, and returns each table and array of tables as one block: a converter reads
each key of a table once.

To read a nested value with the serializer, a converter can use the metadata of its options, for example
`reader.Options.GetTypeInfo<T>().Read(reader)`.

## Report an error at the location of a value

A converter that validates a value once it has read it can report the error at the start of the value. Keep
[CurrentState](cref:Meziantou.Framework.Toml.Serialization.TomlReader.CurrentState) before reading: unlike
[CurrentSpan](cref:Meziantou.Framework.Toml.Serialization.TomlReader.CurrentSpan), it does not compute the line and the column, and its
[Span](cref:Meziantou.Framework.Toml.Serialization.TomlReaderState.Span) computes them only when the error is thrown. When a converter
knows how many keys it writes, the overload of [WriteStartTable](cref:Meziantou.Framework.Toml.Serialization.TomlWriter.WriteStartTable) with a capacity
sizes the table for them:

<!-- ref:../../../tests/Meziantou.Framework.Toml.Tests/NewApiConverterAttributeTests.cs;region=TomlConverter_CurrentState;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed record PortRange(long Min, long Max);

public sealed class PortRangeConverter : TomlConverter<PortRange>
{
    public override PortRange? Read(TomlReader reader)
    {
        // The state is cheap to get: its location is only computed for the error
        var start = reader.CurrentState;
        long min = 0;
        long max = 0;
        reader.Read();
        while (reader.TokenType == TomlTokenType.PropertyName)
        {
            var name = reader.PropertyName;
            reader.Read();
            switch (name)
            {
                case "min":
                    min = reader.GetInt64();
                    break;
                case "max":
                    max = reader.GetInt64();
                    break;
            }

            reader.Read();
        }

        reader.Read(); // The end of the table
        if (min > max)
        {
            const string Message = "The minimum port is greater than the maximum port.";
            throw start.Span is { } span ? new TomlException(span, Message) : new TomlException(Message);
        }

        return new PortRange(min, max);
    }

    public override void Write(TomlWriter writer, PortRange value)
    {
        // The table is sized for its two keys
        writer.WriteStartTable(capacity: 2);
        writer.WritePropertyName("min");
        writer.WriteIntegerValue(value.Min);
        writer.WritePropertyName("max");
        writer.WriteIntegerValue(value.Max);
        writer.WriteEndTable();
    }
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.Toml.Tests/NewApiConverterAttributeTests.cs;region=TomlConverter_CurrentState_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new TomlSerializerOptions { SourceName = "config.toml", Converters = [new PortRangeConverter()] };

var ports = TomlSerializer.Deserialize<Dictionary<string, PortRange>>("web = { min = 80, max = 443 }", options)!;
Assert.Equal(new PortRange(80, 443), ports["web"]);

var ex = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<Dictionary<string, PortRange>>("""
    web = { min = 80, max = 443 }
    admin = { min = 9000, max = 8000 }
    """, options));
Assert.Contains("config.toml(2,9) : error : The minimum port is greater than the maximum port.", ex.Message);
```
<!-- endref -->

The code generated by the source generator does the same for the members of your types.

## Enums as strings

Enums are written as numbers. [TomlStringEnumConverter](cref:Meziantou.Framework.Toml.Serialization.TomlStringEnumConverter) writes their names instead, and reads names, ignoring case, or
numbers. Apply it to an enum or a member with [\[TomlConverter\]](cref:Meziantou.Framework.Toml.Serialization.TomlConverterAttribute):

<!-- ref:../../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlStringEnumConverter_Enum;format=md-fenced-code-block;dedent=true -->
```csharp
[TomlConverter(typeof(TomlStringEnumConverter))]
public enum LogLevel
{
    Information,
    [TomlStringEnumMemberName("warn")]
    Warning,
}
```
<!-- endref -->

Or add it to the converters of the options, or of a context, to apply it to every enum:

<!-- ref:../../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=TomlStringEnumConverter_Options;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new TomlSerializerOptions { Converters = [new TomlStringEnumConverter()] };
```
<!-- endref -->

- [\[TomlStringEnumMemberName\]](cref:Meziantou.Framework.Toml.Serialization.TomlStringEnumMemberNameAttribute) sets the name of a value. That name is the one written, and the one read first: an exact
  match wins over a match in another case. The C# name is read too.
- A flags value is written as a comma-separated list of names. Only a flags enum reads such a list.
