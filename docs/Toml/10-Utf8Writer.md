---
title: UTF-8 writer
description: Write a TOML document as UTF-8 with Utf8TomlWriter, to a stream or a buffer writer.
---

[Utf8TomlWriter](cref:Meziantou.Framework.Toml.Utf8TomlWriter) writes a TOML document as UTF-8, like `Utf8JsonWriter` does for JSON. It writes what you ask in that order, to an `IBufferWriter<byte>` or a `Stream`:

<!-- ref:../../tests/Meziantou.Framework.Toml.Tests/BasicTests.cs;region=Utf8TomlWriter_Write;format=md-fenced-code-block;dedent=true -->
```csharp
var buffer = new System.Buffers.ArrayBufferWriter<byte>();
using (var writer = new Utf8TomlWriter(buffer))
{
    writer.WritePropertyName("title");
    writer.WriteStringValue("My App");
    writer.WriteTableHeader("server");
    writer.WritePropertyName("host");
    writer.WriteStringValue("localhost");
    writer.WritePropertyName("ports");
    writer.WriteStartArray();
    writer.WriteIntegerValue(8080);
    writer.WriteIntegerValue(8081);
    writer.WriteEndArray();
    writer.WriteArrayOfTablesHeader("products");
    writer.WritePropertyName("name");
    writer.WriteStringValue("Hammer");
}

var toml = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
Assert.Equal("""
    title = "My App"
    [server]
    host = "localhost"
    ports = [8080, 8081]
    [[products]]
    name = "Hammer"

    """.ReplaceLineEndings("\n"), toml);
```
<!-- endref -->

## Keys and tables

- [WritePropertyName](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WritePropertyName) writes a key, and the value that follows completes the key/value pair. [WriteDottedPropertyName](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteDottedPropertyName) writes a dotted key, such as `owner.name`.
- [WriteTableHeader](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteTableHeader) writes a `[table]` header, and [WriteArrayOfTablesHeader](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteArrayOfTablesHeader) the header of an element of an array of tables (`[[table]]`). The keys are segments, so a key with a dot is quoted.
- A key that is not a bare key is quoted, with the escape sequences it needs.

TOML requires the keys of a table to come before its sub-tables, and a key to be defined once. Like `Utf8JsonWriter`, the writer does not reorder what you write and does not check duplicate keys: the [serializer](04-Serialization/01-Overview.md) and the [document model](07-DocumentModel.md) do it for you.

## Values

| Value | Method |
| --- | --- |
| String | [WriteStringValue](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteStringValue), with a [TomlStringStyle](cref:Meziantou.Framework.Toml.TomlStringStyle). A literal style the value cannot use, such as a literal string with a quote, falls back to a basic string. |
| Integer | [WriteIntegerValue](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteIntegerValue), in decimal, hexadecimal, octal or binary with [TomlIntegerFormat](cref:Meziantou.Framework.Toml.TomlIntegerFormat) |
| Float | [WriteFloatValue](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteFloatValue), with the shortest text that reads back as the same value, and all the digits of a `decimal` |
| Boolean | [WriteBooleanValue](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteBooleanValue) |
| Date, time, date-time | [WriteDateTimeValue](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteDateTimeValue) |
| Array | [WriteStartArray](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteStartArray), the values, [WriteEndArray](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteEndArray) |
| Inline table | [WriteStartInlineTable](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteStartInlineTable), the keys and values, [WriteEndInlineTable](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteEndInlineTable) |
| TOML text | [WriteRawValue](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteRawValue), which checks that the text is a single value |

[WriteComment](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteComment) writes a comment: after a key/value pair or a header, on the same line, and otherwise on its own line. [WriteBlankLine](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteBlankLine) separates the parts of a document.

## Invalid keys and values

A key or a value that TOML cannot represent throws an exception, such as a string with an unpaired surrogate, or a text given to [WriteRawValue](cref:Meziantou.Framework.Toml.Utf8TomlWriter.WriteRawValue) that is not a single value. The call that throws writes nothing: when you catch the exception, write another key or value and continue the document.

## Options and flushing

[Utf8TomlWriterOptions](cref:Meziantou.Framework.Toml.Utf8TomlWriterOptions) sets the new line, the maximum depth of the arrays and inline tables, including the ones of a raw value, and [SkipValidation](cref:Meziantou.Framework.Toml.Utf8TomlWriterOptions.SkipValidation) to skip the checks of the structure, such as a value written without a key.

The output only uses TOML 1.0 syntax, so TOML 1.0 and 1.1 readers can read it. [AllowHexEscapes](cref:Meziantou.Framework.Toml.Utf8TomlWriterOptions.AllowHexEscapes) writes the control characters with the `\e` and `\xHH` escapes of TOML 1.1 instead.

The writer buffers what it writes. [Flush](cref:Meziantou.Framework.Toml.Utf8TomlWriter.Flush) or dispose it to write the buffer to the destination: it ends the line of the last key/value pair first. [BytesPending](cref:Meziantou.Framework.Toml.Utf8TomlWriter.BytesPending) and [BytesCommitted](cref:Meziantou.Framework.Toml.Utf8TomlWriter.BytesCommitted) tell how much is buffered and written.

When the destination is a `Stream`, the writer only writes to it when it is flushed or disposed, whatever the size of the document. [FlushAsync](cref:Meziantou.Framework.Toml.Utf8TomlWriter.FlushAsync) and [DisposeAsync](cref:Meziantou.Framework.Toml.Utf8TomlWriter.DisposeAsync) only use the asynchronous methods of the stream, so the writer works with a stream that does not allow synchronous I/O, such as an ASP.NET Core response. To limit the memory a large document uses, flush the writer regularly. An `IBufferWriter<byte>` receives the bytes in blocks of about 64 KiB, without waiting for a flush.

When the destination fails, [Dispose](cref:Meziantou.Framework.Toml.Utf8TomlWriter.Dispose) throws its exception and the writer is disposed: a second call does nothing.

To write your own types, a [TomlTable](cref:Meziantou.Framework.Toml.Nodes.TomlTable) or a [TomlDocument](cref:Meziantou.Framework.Toml.TomlDocument), call [WriteTo](cref:Meziantou.Framework.Toml.Nodes.TomlNode.WriteTo) or use [TomlSerializer](cref:Meziantou.Framework.Toml.TomlSerializer), which also writes UTF-8 to an `IBufferWriter<byte>` or a `Stream`.
