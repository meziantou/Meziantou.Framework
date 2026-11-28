using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text;
using Meziantou.Framework.Toml.Serialization;
using Meziantou.Framework.Toml.Serialization.Internal;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml;

/// <summary>
/// Serializes and deserializes TOML payloads, following a <c>System.Text.Json</c>-style API shape.
/// </summary>
public static partial class TomlSerializer
{
    private const string ReflectionBasedSerializationMessage =
        "Reflection-based TOML serialization is not compatible with trimming/NativeAOT. " +
        "Use a source-generated TomlSerializerContext or pass a TomlTypeInfo instance.";

    private const int StreamReadBufferSize = 16 * 1024;

    internal static void ThrowIfInputTooLong(long length, TomlSerializerOptions options, string unit)
    {
        if (options.MaxInputLength > 0 && length > options.MaxInputLength)
        {
            throw new TomlException($"The TOML input is longer than {options.MaxInputLength} {unit}. Change {nameof(TomlSerializerOptions)}.{nameof(TomlSerializerOptions.MaxInputLength)} to allow longer input.");
        }
    }

    internal static string ReadText(TextReader reader, TomlSerializerOptions options)
    {
        if (options.MaxInputLength == 0)
        {
            return reader.ReadToEnd();
        }

        // Read no further than the limit, so a very long input is not loaded in memory
        var builder = new StringBuilder();
        var buffer = new char[Math.Min(StreamReadBufferSize, options.MaxInputLength) + 1];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            builder.Append(buffer, 0, read);
            ThrowIfInputTooLong(builder.Length, options, "characters");
        }

        return builder.ToString();
    }

    private static TomlDocument ReadStream(Stream stream, TomlSerializerOptions options)
    {
        var buffer = new MemoryStream();
        if (options.MaxInputLength == 0)
        {
            stream.CopyTo(buffer);
        }
        else
        {
            var chunk = new byte[Math.Min(StreamReadBufferSize, options.MaxInputLength) + 1];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                buffer.Write(chunk, 0, read);
                ThrowIfInputTooLong(buffer.Length, options, "bytes");
            }
        }

        return DecodeStream(buffer, options);
    }

    private static async Task<TomlDocument> ReadStreamAsync(Stream stream, TomlSerializerOptions options, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        if (options.MaxInputLength == 0)
        {
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var chunk = new byte[Math.Min(StreamReadBufferSize, options.MaxInputLength) + 1];
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
                ThrowIfInputTooLong(buffer.Length, options, "bytes");
            }
        }

        return DecodeStream(buffer, options);
    }

    // The bytes of the stream are parsed as they are. Invalid UTF-8 is reported as a TomlException with its location, so
    // TryDeserialize returns false.
    private static TomlDocument DecodeStream(MemoryStream buffer, TomlSerializerOptions options)
    {
        var bytes = buffer.GetBuffer();
        var length = (int)buffer.Length;
        ValidateUtf8(bytes.AsSpan(0, length), options);
        return TomlDocument.Parse(bytes.AsMemory(0, length), options.GetDocumentOptions());
    }

    internal static void ValidateUtf8(ReadOnlySpan<byte> bytes, TomlSerializerOptions options)
    {
        if (System.Text.Unicode.Utf8.IsValid(bytes))
        {
            return;
        }

        var length = bytes.Length;
        {
            // Located like the errors of the parser: the BOM is not part of the text, and the offset and the column count UTF-16 code units. The bytes before the invalid one are valid UTF-8.
            var index = Math.Clamp(Helpers.TomlErrorText.GetFirstInvalidUtf8Index(bytes), 0, length);
            var textStart = length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? Math.Min(3, index) : 0;
            var lineStart = Math.Max(textStart, bytes[..index].LastIndexOf((byte)'\n') + 1);
            var line = bytes[..index].Count((byte)'\n');
            var column = Encoding.UTF8.GetCharCount(bytes[lineStart..index]);

            var position = new TomlTextPosition(Encoding.UTF8.GetCharCount(bytes[textStart..index]), line, column);
            throw new TomlException(new TomlSourceSpan(options.SourceName ?? string.Empty, position, position), $"Invalid UTF-8 byte sequence at byte offset {index}.", new DecoderFallbackException("The input is not valid UTF-8.", bytes[index..Math.Min(length, index + 4)].ToArray(), index));
        }
    }

    private static async Task WriteToStreamAsync(Stream stream, Action<TextWriter> write, CancellationToken cancellationToken)
    {
        // The document is built in memory anyway, so only the copy to the stream is asynchronous
        using var writer = new TomlUtf8TextWriter();
        write(writer);
        await stream.WriteAsync(writer.Output.WrittenMemory, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void WriteToStream(Stream stream, Action<TextWriter> write)
    {
        var writer = TomlUtf8TextWriter.Rent();
        try
        {
            write(writer);
            stream.Write(writer.Output.WrittenSpan);
        }
        finally
        {
            TomlUtf8TextWriter.Return(writer);
        }
    }

    private static void WriteToBufferWriter(IBufferWriter<byte> bufferWriter, Action<TextWriter> write)
    {
        var writer = TomlUtf8TextWriter.Rent();
        try
        {
            write(writer);
            var written = writer.Output.WrittenSpan;
            written.CopyTo(bufferWriter.GetSpan(written.Length));
            bufferWriter.Advance(written.Length);
        }
        finally
        {
            TomlUtf8TextWriter.Return(writer);
        }
    }

    private static byte[] WriteToUtf8Bytes(Action<TextWriter> write)
    {
        var writer = TomlUtf8TextWriter.Rent();
        try
        {
            write(writer);
            return writer.Output.WrittenSpan.ToArray();
        }
        finally
        {
            TomlUtf8TextWriter.Return(writer);
        }
    }

    /// <summary>
    /// Gets a value indicating whether reflection-based serialization is enabled by default.
    /// </summary>
    /// <remarks>
    /// This property is the trimming feature switch: every reflection-based code path is guarded by it, so the trimmer
    /// removes them when the switch is disabled.
    /// </remarks>
    [FeatureSwitchDefinition(TomlSerializerFeatureSwitches.ReflectionSwitchName)]
    public static bool IsReflectionEnabledByDefault { get; } = TomlSerializerFeatureSwitches.IsReflectionEnabledByDefault;

    /// <summary>
    /// Serializes a value into TOML text.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static string Serialize<T>(T value, TomlSerializerOptions? options = null)
        => Serialize((object?)value, typeof(T), options);

    /// <summary>
    /// Serializes a value into TOML text using generated metadata from a serializer context.
    /// </summary>
    public static string Serialize<T>(T value, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Serialize(value, typeof(T), context);
    }

    /// <summary>
    /// Serializes a value into TOML text using an explicit input type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static string Serialize(object? value, Type inputType, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var operationState = new TomlSerializationOperationState(effectiveOptions);
        var typeInfo = ResolveTypeInfo(operationState, inputType);
        return SerializeToString(value, typeInfo, operationState);
    }

    /// <summary>
    /// Serializes a value into TOML text using generated metadata from a serializer context.
    /// </summary>
    public static string Serialize(object? value, Type inputType, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, inputType);
        return SerializeToString(value, typeInfo, new TomlSerializationOperationState(typeInfo.Options));
    }

    /// <summary>
    /// Serializes a value into TOML text using explicit metadata.
    /// </summary>
    public static string Serialize<T>(T value, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return SerializeToString(value, typeInfo, new TomlSerializationOperationState(typeInfo.Options));
    }

    /// <summary>
    /// Serializes a value to a writer using explicit metadata.
    /// </summary>
    public static void Serialize<T>(TextWriter writer, T value, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(typeInfo);
        Serialize(writer, (object?)value, (TomlTypeInfo)typeInfo);
    }

    /// <summary>
    /// Serializes a value into TOML text using explicit metadata.
    /// </summary>
    public static string Serialize(object? value, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return SerializeToString(value, typeInfo, new TomlSerializationOperationState(typeInfo.Options));
    }

    private static string SerializeToString(object? value, TomlTypeInfo typeInfo, TomlSerializationOperationState operationState)
    {
        var writer = TomlUtf8TextWriter.Rent();
        try
        {
            Serialize(writer, value, typeInfo, operationState);
            return Encoding.UTF8.GetString(writer.Output.WrittenSpan);
        }
        finally
        {
            TomlUtf8TextWriter.Return(writer);
        }
    }

    /// <summary>
    /// Serializes a value to a writer.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static void Serialize<T>(TextWriter writer, T value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        Serialize(writer, (object?)value, typeof(T), options);
    }

    /// <summary>
    /// Serializes a value to a writer using an explicit input type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static void Serialize(TextWriter writer, object? value, Type inputType, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(inputType);
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo(effectiveOptions, inputType);
        Serialize(writer, value, typeInfo);
    }

    /// <summary>
    /// Serializes a value to a writer using generated metadata from a serializer context.
    /// </summary>
    public static void Serialize<T>(TextWriter writer, T value, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(context);
        Serialize(writer, (object?)value, typeof(T), context);
    }

    /// <summary>
    /// Serializes a value to a writer using an explicit input type and generated metadata from a serializer context.
    /// </summary>
    public static void Serialize(TextWriter writer, object? value, Type inputType, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, inputType);
        Serialize(writer, value, typeInfo);
    }

    /// <summary>
    /// Serializes a value to a stream using UTF-8 encoding.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static void Serialize<T>(Stream stream, T value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Serialize(stream, (object?)value, typeof(T), options);
    }

    /// <summary>
    /// Serializes a value to a stream using UTF-8 encoding and an explicit input type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static void Serialize(Stream stream, object? value, Type inputType, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(inputType);

        WriteToStream(stream, writer => Serialize(writer, value, inputType, options));
    }

    /// <summary>
    /// Serializes a value to a stream using UTF-8 encoding and generated metadata from a serializer context.
    /// </summary>
    public static void Serialize<T>(Stream stream, T value, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);
        Serialize(stream, (object?)value, typeof(T), context);
    }

    /// <summary>
    /// Serializes a value to a stream using UTF-8 encoding, an explicit input type, and generated metadata from a serializer context.
    /// </summary>
    public static void Serialize(Stream stream, object? value, Type inputType, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);

        WriteToStream(stream, writer => Serialize(writer, value, inputType, context));
    }

    /// <summary>
    /// Serializes a value to a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static void Serialize(Stream stream, object? value, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);

        WriteToStream(stream, writer => Serialize(writer, value, typeInfo));
    }

    /// <summary>
    /// Serializes a value to a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static void Serialize<T>(Stream stream, T value, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        WriteToStream(stream, writer => Serialize(writer, value, typeInfo));
    }

    /// <summary>
    /// Deserializes a TOML payload from text.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static T? Deserialize<T>(string toml, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toml);
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo(effectiveOptions, typeof(T));
        return (T?)Deserialize(toml, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from text using generated metadata from a serializer context.
    /// </summary>
    public static T? Deserialize<T>(string toml, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, typeof(T));
        return (T?)Deserialize(toml, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from text using explicit metadata.
    /// </summary>
    public static T? Deserialize<T>(string toml, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return (T?)Deserialize(toml, (TomlTypeInfo)typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from text into an explicit destination type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static object? Deserialize(string toml, Type returnType, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(returnType);

        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo(effectiveOptions, returnType);
        return Deserialize(toml, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from text into an explicit destination type using generated metadata from a serializer context.
    /// </summary>
    public static object? Deserialize(string toml, Type returnType, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, returnType);
        return Deserialize(toml, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a text reader.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static T? Deserialize<T>(TextReader reader, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo(effectiveOptions, typeof(T));
        return (T?)Deserialize(reader, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a text reader using generated metadata from a serializer context.
    /// </summary>
    public static T? Deserialize<T>(TextReader reader, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, typeof(T));
        return (T?)Deserialize(reader, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a text reader using explicit metadata.
    /// </summary>
    public static T? Deserialize<T>(TextReader reader, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return (T?)Deserialize(reader, (TomlTypeInfo)typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a text reader into an explicit destination type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static object? Deserialize(TextReader reader, Type returnType, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);

        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo(effectiveOptions, returnType);
        return Deserialize(reader, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a text reader into an explicit destination type using generated metadata from a serializer context.
    /// </summary>
    public static object? Deserialize(TextReader reader, Type returnType, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, returnType);
        return Deserialize(reader, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a text reader using explicit metadata.
    /// </summary>
    public static object? Deserialize(TextReader reader, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeInfo);

        return Deserialize(ReadText(reader, typeInfo.Options), typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a stream using UTF-8 encoding.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static T? Deserialize<T>(Stream stream, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo(effectiveOptions, typeof(T));
        return (T?)Deserialize(stream, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a stream using UTF-8 encoding and generated metadata from a serializer context.
    /// </summary>
    public static T? Deserialize<T>(Stream stream, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, typeof(T));
        return (T?)Deserialize(stream, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static T? Deserialize<T>(Stream stream, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return (T?)Deserialize(stream, (TomlTypeInfo)typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a stream using UTF-8 encoding into an explicit destination type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static object? Deserialize(Stream stream, Type returnType, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(returnType);

        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo(effectiveOptions, returnType);
        return Deserialize(stream, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a stream using UTF-8 encoding into an explicit destination type using generated metadata from a serializer context.
    /// </summary>
    public static object? Deserialize(Stream stream, Type returnType, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);

        var typeInfo = ResolveTypeInfo(context, returnType);
        return Deserialize(stream, typeInfo);
    }

    /// <summary>
    /// Deserializes a TOML payload from a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static object? Deserialize(Stream stream, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);

        return DeserializeDocument(ReadStream(stream, typeInfo.Options), typeInfo);
    }

    /// <summary>
    /// Asynchronously deserializes a TOML payload from a stream using UTF-8 encoding.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static ValueTask<T?> DeserializeAsync<T>(Stream stream, TomlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var typeInfo = ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T));
        return DeserializeAsyncCore<T>(stream, typeInfo, cancellationToken);
    }

    /// <summary>
    /// Asynchronously deserializes a TOML payload from a stream using UTF-8 encoding and generated metadata from a serializer context.
    /// </summary>
    public static ValueTask<T?> DeserializeAsync<T>(Stream stream, TomlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);
        return DeserializeAsyncCore<T>(stream, ResolveTypeInfo(context, typeof(T)), cancellationToken);
    }

    /// <summary>
    /// Asynchronously deserializes a TOML payload from a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static ValueTask<T?> DeserializeAsync<T>(Stream stream, TomlTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeAsyncCore<T>(stream, typeInfo, cancellationToken);
    }

    /// <summary>
    /// Asynchronously deserializes a TOML payload from a stream using UTF-8 encoding into an explicit destination type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static ValueTask<object?> DeserializeAsync(Stream stream, Type returnType, TomlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(returnType);
        var typeInfo = ResolveTypeInfo(options ?? TomlSerializerOptions.Default, returnType);
        return DeserializeAsyncCore<object>(stream, typeInfo, cancellationToken);
    }

    /// <summary>
    /// Asynchronously deserializes a TOML payload from a stream using UTF-8 encoding into an explicit destination type using generated metadata from a serializer context.
    /// </summary>
    public static ValueTask<object?> DeserializeAsync(Stream stream, Type returnType, TomlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        return DeserializeAsyncCore<object>(stream, ResolveTypeInfo(context, returnType), cancellationToken);
    }

    /// <summary>
    /// Asynchronously deserializes a TOML payload from a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static ValueTask<object?> DeserializeAsync(Stream stream, TomlTypeInfo typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeAsyncCore<object>(stream, typeInfo, cancellationToken);
    }

    private static async ValueTask<T?> DeserializeAsyncCore<T>(Stream stream, TomlTypeInfo typeInfo, CancellationToken cancellationToken)
    {
        var document = await ReadStreamAsync(stream, typeInfo.Options, cancellationToken).ConfigureAwait(false);
        return (T?)DeserializeDocument(document, typeInfo);
    }

    /// <summary>
    /// Asynchronously serializes a value to a stream using UTF-8 encoding.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static Task SerializeAsync<T>(Stream stream, T value, TomlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return SerializeAsync(stream, value, typeof(T), options, cancellationToken);
    }

    /// <summary>
    /// Asynchronously serializes a value to a stream using UTF-8 encoding and an explicit input type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static Task SerializeAsync(Stream stream, object? value, Type inputType, TomlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(inputType);
        return WriteToStreamAsync(stream, writer => Serialize(writer, value, inputType, options), cancellationToken);
    }

    /// <summary>
    /// Asynchronously serializes a value to a stream using UTF-8 encoding and generated metadata from a serializer context.
    /// </summary>
    public static Task SerializeAsync<T>(Stream stream, T value, TomlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);
        return SerializeAsync(stream, value, typeof(T), context, cancellationToken);
    }

    /// <summary>
    /// Asynchronously serializes a value to a stream using UTF-8 encoding, an explicit input type, and generated metadata from a serializer context.
    /// </summary>
    public static Task SerializeAsync(Stream stream, object? value, Type inputType, TomlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        return WriteToStreamAsync(stream, writer => Serialize(writer, value, inputType, context), cancellationToken);
    }

    /// <summary>
    /// Asynchronously serializes a value to a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static Task SerializeAsync(Stream stream, object? value, TomlTypeInfo typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return WriteToStreamAsync(stream, writer => Serialize(writer, value, typeInfo), cancellationToken);
    }

    /// <summary>
    /// Asynchronously serializes a value to a stream using UTF-8 encoding and explicit metadata.
    /// </summary>
    public static Task SerializeAsync<T>(Stream stream, T value, TomlTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return WriteToStreamAsync(stream, writer => Serialize(writer, value, typeInfo), cancellationToken);
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from text.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static bool TryDeserialize<T>(string toml, [NotNullWhen(true)] out T? value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toml);
        try
        {
            value = (T?)DeserializeToFirstError(toml, ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T)));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from text into an explicit destination type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static bool TryDeserialize(string toml, Type returnType, [NotNullWhen(true)] out object? value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(returnType);
        try
        {
            value = DeserializeToFirstError(toml, ResolveTypeInfo(options ?? TomlSerializerOptions.Default, returnType));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from text using generated metadata from a serializer context.
    /// </summary>
    public static bool TryDeserialize<T>(string toml, TomlSerializerContext context, [NotNullWhen(true)] out T? value)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            value = (T?)DeserializeToFirstError(toml, ResolveTypeInfo(context, typeof(T)));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from text into an explicit destination type using generated metadata from a serializer context.
    /// </summary>
    public static bool TryDeserialize(string toml, Type returnType, TomlSerializerContext context, [NotNullWhen(true)] out object? value)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            value = DeserializeToFirstError(toml, ResolveTypeInfo(context, returnType));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a text reader.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static bool TryDeserialize<T>(TextReader reader, [NotNullWhen(true)] out T? value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            value = (T?)DeserializeToFirstError(reader, ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T)));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a text reader into an explicit destination type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static bool TryDeserialize(TextReader reader, Type returnType, [NotNullWhen(true)] out object? value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);
        try
        {
            value = DeserializeToFirstError(reader, ResolveTypeInfo(options ?? TomlSerializerOptions.Default, returnType));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a text reader using generated metadata from a serializer context.
    /// </summary>
    public static bool TryDeserialize<T>(TextReader reader, TomlSerializerContext context, [NotNullWhen(true)] out T? value)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            value = (T?)DeserializeToFirstError(reader, ResolveTypeInfo(context, typeof(T)));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a text reader into an explicit destination type using generated metadata from a serializer context.
    /// </summary>
    public static bool TryDeserialize(TextReader reader, Type returnType, TomlSerializerContext context, [NotNullWhen(true)] out object? value)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            value = DeserializeToFirstError(reader, ResolveTypeInfo(context, returnType));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a stream using UTF-8 encoding.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static bool TryDeserialize<T>(Stream stream, [NotNullWhen(true)] out T? value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            value = (T?)DeserializeToFirstError(stream, ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T)));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a stream using UTF-8 encoding into an explicit destination type.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static bool TryDeserialize(Stream stream, Type returnType, [NotNullWhen(true)] out object? value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(returnType);
        try
        {
            value = DeserializeToFirstError(stream, ResolveTypeInfo(options ?? TomlSerializerOptions.Default, returnType));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a stream using UTF-8 encoding and generated metadata from a serializer context.
    /// </summary>
    public static bool TryDeserialize<T>(Stream stream, TomlSerializerContext context, [NotNullWhen(true)] out T? value)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            value = (T?)DeserializeToFirstError(stream, ResolveTypeInfo(context, typeof(T)));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a stream using UTF-8 encoding into an explicit destination type using generated metadata from a serializer context.
    /// </summary>
    public static bool TryDeserialize(Stream stream, Type returnType, TomlSerializerContext context, [NotNullWhen(true)] out object? value)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            value = DeserializeToFirstError(stream, ResolveTypeInfo(context, returnType));
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from text using explicit metadata.
    /// </summary>
    public static bool TryDeserialize<T>(string toml, TomlTypeInfo<T> typeInfo, [NotNullWhen(true)] out T? value)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            value = (T?)DeserializeToFirstError(toml, typeInfo);
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from text using explicit metadata.
    /// </summary>
    public static bool TryDeserialize(string toml, TomlTypeInfo typeInfo, [NotNullWhen(true)] out object? value)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            value = DeserializeToFirstError(toml, typeInfo);
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a text reader using explicit metadata.
    /// </summary>
    public static bool TryDeserialize<T>(TextReader reader, TomlTypeInfo<T> typeInfo, [NotNullWhen(true)] out T? value)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            value = (T?)DeserializeToFirstError(reader, typeInfo);
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a text reader using explicit metadata.
    /// </summary>
    public static bool TryDeserialize(TextReader reader, TomlTypeInfo typeInfo, [NotNullWhen(true)] out object? value)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            value = DeserializeToFirstError(reader, typeInfo);
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a stream using UTF-8 encoding using explicit metadata.
    /// </summary>
    public static bool TryDeserialize<T>(Stream stream, TomlTypeInfo<T> typeInfo, [NotNullWhen(true)] out T? value)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            value = (T?)DeserializeToFirstError(stream, typeInfo);
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Attempts to deserialize a TOML payload from a stream using UTF-8 encoding using explicit metadata.
    /// </summary>
    public static bool TryDeserialize(Stream stream, TomlTypeInfo typeInfo, [NotNullWhen(true)] out object? value)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            value = DeserializeToFirstError(stream, typeInfo);
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Deserializes a TOML payload from text using explicit metadata.
    /// </summary>
    public static object? Deserialize(string toml, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(toml);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ThrowIfInputTooLong(toml.Length, typeInfo.Options, "characters");

        var operationState = new TomlSerializationOperationState(typeInfo.Options);
        var reader = TomlReader.Create(toml, typeInfo.Options, operationState);
        try
        {
            return DeserializeCore(reader, typeInfo);
        }
        finally
        {
            reader.ReleaseDocument();
        }
    }

    // TryDeserialize discards the errors, so it stops at the first one instead of recording the errors of the whole document
    private static object? DeserializeToFirstError(string toml, TomlTypeInfo typeInfo)
    {
        ThrowIfInputTooLong(toml.Length, typeInfo.Options, "characters");

        var operationState = new TomlSerializationOperationState(typeInfo.Options);
        var reader = TomlReader.Create(toml, typeInfo.Options, operationState);
        try
        {
            return DeserializeCore(reader, typeInfo, recoverValueErrors: false);
        }
        finally
        {
            reader.ReleaseDocument();
        }
    }

    private static object? DeserializeToFirstError(TextReader reader, TomlTypeInfo typeInfo) => DeserializeToFirstError(ReadText(reader, typeInfo.Options), typeInfo);

    private static object? DeserializeToFirstError(Stream stream, TomlTypeInfo typeInfo) => DeserializeDocument(ReadStream(stream, typeInfo.Options), typeInfo, recoverValueErrors: false);

    private static object? DeserializeDocument(TomlDocument document, TomlTypeInfo typeInfo, bool recoverValueErrors = true, bool ownsDocument = true)
    {
        var reader = TomlReader.Create(document, ownsDocument, typeInfo.Options, new TomlSerializationOperationState(typeInfo.Options));
        try
        {
            return DeserializeCore(reader, typeInfo, recoverValueErrors);
        }
        finally
        {
            reader.ReleaseDocument();
        }
    }

    private static object? DeserializeUtf8(ReadOnlySpan<byte> utf8Toml, TomlTypeInfo typeInfo, bool recoverValueErrors = true)
    {
        var options = typeInfo.Options;
        ThrowIfInputTooLong(utf8Toml.Length, options, "bytes");
        ValidateUtf8(utf8Toml, options);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(1, utf8Toml.Length));
        utf8Toml.CopyTo(buffer);
        return DeserializeDocument(TomlDocument.ParseOwned(buffer, utf8Toml.Length, options.GetDocumentOptions()), typeInfo, recoverValueErrors);
    }

    private static object? DeserializeCore(TomlReader reader, TomlTypeInfo typeInfo, bool recoverValueErrors = true)
    {
        // The errors of the values are recorded and reported together at the end
        reader.OperationState.RecordsValueErrors = true;
        reader.OperationState.RecoversValueErrors = recoverValueErrors;
        object? value;
        try
        {
            reader.Read(); // StartDocument
            reader.Read(); // value start

            var options = typeInfo.Options;
            if (options.RootValueHandling == TomlRootValueHandling.WrapInRootKey)
            {
                if (reader.TokenType != TomlTokenType.StartTable)
                {
                    throw reader.CreateException($"Expected a TOML table at the document root but was {reader.TokenType}.");
                }

                reader.Read();
                while (reader.TokenType != TomlTokenType.EndTable)
                {
                    if (reader.TokenType != TomlTokenType.PropertyName)
                    {
                        throw reader.CreateException($"Expected {TomlTokenType.PropertyName} token but was {reader.TokenType}.");
                    }

                    var name = reader.PropertyName;
                    reader.Read();
                    if (string.Equals(name, options.RootValueKeyName, StringComparison.Ordinal))
                    {
                        value = typeInfo.ReadAsObject(reader);
                        ThrowIfDiagnostics(reader.OperationState);
                        return value;
                    }

                    reader.Skip();
                }

                throw reader.CreateException($"The root value key '{options.RootValueKeyName}' was not found.");
            }

            value = typeInfo.ReadAsObject(reader);
        }
        catch (TomlException ex) when (reader.OperationState.HasDiagnostics && !ex.IsConfigurationError)
        {
            // An error without a location, such as one thrown by a validation callback, is reported with the others where the
            // reading stopped, instead of being dropped
            var located = ex.Diagnostics.Count == 0 && ex.Span is null && !reader.OperationState.IsRecordedValueError(ex)
                ? new TomlException(reader.CurrentSpan ?? new TomlSourceSpan(reader.Options.SourceName ?? string.Empty, default, default), ex.Message, ex)
                : ex;
            reader.OperationState.AddDiagnostics(located);
            ThrowIfDiagnostics(reader.OperationState);
            throw;
        }

        ThrowIfDiagnostics(reader.OperationState);
        return value;
    }

    private static void ThrowIfDiagnostics(TomlSerializationOperationState operationState)
    {
        if (operationState.Diagnostics is { Count: > 0 } diagnostics)
        {
            throw new TomlException(diagnostics);
        }
    }

    /// <summary>
    /// Serializes a value to a writer using explicit metadata.
    /// </summary>
    public static void Serialize(TextWriter writer, object? value, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        Serialize(writer, value, typeInfo, new TomlSerializationOperationState(typeInfo.Options));
    }

    private static void Serialize(TextWriter writer, object? value, TomlTypeInfo typeInfo, TomlSerializationOperationState operationState)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(typeInfo);
        ArgumentNullException.ThrowIfNull(operationState);

        // The non-generic overloads accept any value, which the metadata of another type cannot write
        if (value is not null && !typeInfo.Type.IsInstanceOfType(value))
        {
            throw new ArgumentException($"The value of type '{value.GetType().FullName}' is not compatible with the type '{typeInfo.Type.FullName}'.", nameof(value));
        }

        var options = typeInfo.Options;
        // The table is written directly when the converters would not change any value
        if (options.RootValueHandling != TomlRootValueHandling.WrapInRootKey &&
            options.MetadataStore is null &&
            options.Converters.Count == 0 &&
            typeInfo.Type == typeof(Meziantou.Framework.Toml.Nodes.TomlTable) &&
            value is Meziantou.Framework.Toml.Nodes.TomlTable rootTable &&
            Meziantou.Framework.Toml.Serialization.Internal.TomlModelTextWriter.CanWriteDirectly(rootTable, options))
        {
            WriteDocument(writer, rootTable, options);
            return;
        }

        var utf8Output = (writer as TomlUtf8TextWriter)?.Output;
        var tomlWriter = new TomlWriter(utf8Output is null ? writer : null, utf8Output, options, operationState);
        tomlWriter.WriteStartDocument();

        if (options.RootValueHandling == TomlRootValueHandling.WrapInRootKey)
        {
            tomlWriter.WriteStartTable();
            tomlWriter.WritePropertyNameLiteral(options.RootValueKeyName);
            typeInfo.Write(tomlWriter, value);
            tomlWriter.WriteEndTable();
        }
        else
        {
            typeInfo.Write(tomlWriter, value);
        }

        tomlWriter.WriteEndDocument();
    }

    private static void WriteDocument(TextWriter writer, Nodes.TomlTable table, TomlSerializerOptions options)
    {
        if (writer is TomlUtf8TextWriter utf8Writer)
        {
            TomlModelTextWriter.WriteDocument(utf8Writer.Output, table, options);
            return;
        }

        using var output = new Helpers.TomlOutputBuffer();
        TomlModelTextWriter.WriteDocument(output, table, options);
        TomlWriter.WriteUtf8(writer, output.WrittenSpan);
    }

    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    private static TomlTypeInfo ResolveTypeInfo(TomlSerializerOptions options, Type type)
    {
        return ResolveTypeInfo(new TomlSerializationOperationState(options), type);
    }

    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    private static TomlTypeInfo ResolveTypeInfo(TomlSerializationOperationState operationState, Type type)
    {
        return operationState.ResolveTypeInfo(type);
    }

    private static TomlTypeInfo ResolveTypeInfo(TomlSerializerContext context, Type type)
    {
        var typeInfo = context.GetTypeInfo(type, context.Options);
        if (typeInfo is null)
        {
            throw TomlException.CreateConfigurationError($"No generated metadata is available for type '{type.FullName}' in the provided context.");
        }

        return typeInfo;
    }
}
