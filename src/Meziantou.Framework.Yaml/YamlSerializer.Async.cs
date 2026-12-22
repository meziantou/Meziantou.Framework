using System.Buffers;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml;

public static partial class YamlSerializer
{
    // The size of the first buffer of a stream whose length is not known
    private const int AsyncReadBufferSize = 16 * 1024;

    // The length of a stream is only a hint: the buffer grows with the bytes that are really read past this size
    private const int AsyncReadMaxInitialCapacity = 1024 * 1024;

    /// <summary>Asynchronously serializes a value to a stream using UTF-8 encoding.</summary>
    /// <typeparam name="T">The CLR type to serialize.</typeparam>
    /// <param name="utf8Stream">The destination stream.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="options">The serializer options. If <see langword="null"/>, <see cref="YamlSerializerOptions.Default"/> is used.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task that completes when the document is written to the stream.</returns>
    /// <remarks>
    /// The value is serialized to memory, then written to the stream: nothing is written when the serialization fails. The
    /// stream is neither flushed nor closed.
    /// </remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Yaml.Tests/Serialization/YamlSerializerStreamTests.cs" ref:region="YamlSerializer_Async" ref:dedent="true">
    /// using var stream = new MemoryStream();
    /// await YamlSerializer.SerializeAsync(stream, new Dictionary&lt;string, int&gt; { ["http"] = 80, ["https"] = 443 });
    ///
    /// stream.Position = 0;
    /// var ports = await YamlSerializer.DeserializeAsync&lt;Dictionary&lt;string, int&gt;&gt;(stream);
    /// Assert.Equal(443, ports!["https"]);
    /// </code>
    /// </example>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> is <see langword="null"/>.</exception>
    public static Task SerializeAsync<T>(Stream utf8Stream, T value, YamlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        return Core(utf8Stream, value, options, cancellationToken);

        static async Task Core(Stream utf8Stream, T value, YamlSerializerOptions? options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var utf8Yaml = SerializeToUtf8Bytes(value, options);
            await utf8Stream.WriteAsync(utf8Yaml, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asynchronously serializes a value to a stream using UTF-8 encoding and generated metadata from a serializer context.</summary>
    /// <typeparam name="T">The CLR type to serialize.</typeparam>
    /// <param name="utf8Stream">The destination stream.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="context">The source-generated serializer context.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task that completes when the document is written to the stream.</returns>
    /// <remarks>
    /// The value is serialized to memory, then written to the stream: nothing is written when the serialization fails. The
    /// stream is neither flushed nor closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No generated metadata is available for <typeparamref name="T"/> in <paramref name="context"/>.</exception>
    public static Task SerializeAsync<T>(Stream utf8Stream, T value, YamlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(context);
        return Core(utf8Stream, value, context, cancellationToken);

        static async Task Core(Stream utf8Stream, T value, YamlSerializerContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var utf8Yaml = SerializeToUtf8Bytes(value, context);
            await utf8Stream.WriteAsync(utf8Yaml, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asynchronously serializes a value to a stream using UTF-8 encoding.</summary>
    /// <param name="utf8Stream">The destination stream.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="inputType">The declared input type.</param>
    /// <param name="options">The serializer options. If <see langword="null"/>, <see cref="YamlSerializerOptions.Default"/> is used.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task that completes when the document is written to the stream.</returns>
    /// <remarks>
    /// The value is serialized to memory, then written to the stream: nothing is written when the serialization fails. The
    /// stream is neither flushed nor closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="inputType"/> is <see langword="null"/>.</exception>
    public static Task SerializeAsync(Stream utf8Stream, object? value, Type inputType, YamlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(inputType);
        return Core(utf8Stream, value, inputType, options, cancellationToken);

        static async Task Core(Stream utf8Stream, object? value, Type inputType, YamlSerializerOptions? options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var utf8Yaml = SerializeToUtf8Bytes(value, inputType, options);
            await utf8Stream.WriteAsync(utf8Yaml, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asynchronously serializes a value to a stream using UTF-8 encoding and generated metadata from a serializer context.</summary>
    /// <param name="utf8Stream">The destination stream.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="inputType">The declared input type.</param>
    /// <param name="context">The source-generated serializer context.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task that completes when the document is written to the stream.</returns>
    /// <remarks>
    /// The value is serialized to memory, then written to the stream: nothing is written when the serialization fails. The
    /// stream is neither flushed nor closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/>, <paramref name="inputType"/>, or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No generated metadata is available for <paramref name="inputType"/> in <paramref name="context"/>.</exception>
    public static Task SerializeAsync(Stream utf8Stream, object? value, Type inputType, YamlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(inputType);
        ArgumentNullException.ThrowIfNull(context);
        return Core(utf8Stream, value, inputType, context, cancellationToken);

        static async Task Core(Stream utf8Stream, object? value, Type inputType, YamlSerializerContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var utf8Yaml = SerializeToUtf8Bytes(value, inputType, context);
            await utf8Stream.WriteAsync(utf8Yaml, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asynchronously serializes a value to a stream using UTF-8 encoding and explicit type metadata.</summary>
    /// <typeparam name="T">The CLR type to serialize.</typeparam>
    /// <param name="utf8Stream">The destination stream.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="typeInfo">The metadata used for serialization.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task that completes when the document is written to the stream.</returns>
    /// <remarks>
    /// The value is serialized to memory, then written to the stream: nothing is written when the serialization fails. The
    /// stream is neither flushed nor closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="typeInfo"/> is <see langword="null"/>.</exception>
    public static Task SerializeAsync<T>(Stream utf8Stream, T value, YamlTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return Core(utf8Stream, value, typeInfo, cancellationToken);

        static async Task Core(Stream utf8Stream, T value, YamlTypeInfo<T> typeInfo, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var utf8Yaml = SerializeToUtf8Bytes(value, typeInfo);
            await utf8Stream.WriteAsync(utf8Yaml, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asynchronously serializes a value to a stream using UTF-8 encoding and explicit type metadata.</summary>
    /// <param name="utf8Stream">The destination stream.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="typeInfo">The metadata used for serialization.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task that completes when the document is written to the stream.</returns>
    /// <remarks>
    /// The value is serialized to memory, then written to the stream: nothing is written when the serialization fails. The
    /// stream is neither flushed nor closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="typeInfo"/> is <see langword="null"/>.</exception>
    public static Task SerializeAsync(Stream utf8Stream, object? value, YamlTypeInfo typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return Core(utf8Stream, value, typeInfo, cancellationToken);

        static async Task Core(Stream utf8Stream, object? value, YamlTypeInfo typeInfo, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var utf8Yaml = SerializeToUtf8Bytes(value, typeInfo);
            await utf8Stream.WriteAsync(utf8Yaml, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asynchronously deserializes YAML from a stream using UTF-8 encoding.</summary>
    /// <typeparam name="T">The destination CLR type.</typeparam>
    /// <param name="utf8Stream">The source stream.</param>
    /// <param name="options">The serializer options. If <see langword="null"/>, <see cref="YamlSerializerOptions.Default"/> is used.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The deserialized value.</returns>
    /// <remarks>
    /// The stream is read to its end into a pooled buffer, then the value is deserialized as the synchronous methods do. Set
    /// <see cref="YamlSerializerOptions.MaxInputLength"/> to limit the size of the buffer. The stream is not closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="YamlException">The input is not valid YAML, does not match the type, or exceeds a limit of the options.</exception>
    public static ValueTask<T?> DeserializeAsync<T>(Stream utf8Stream, YamlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        return DeserializeAsyncCore<T>(ResolveTypeInfo(options ?? YamlSerializerOptions.Default, typeof(T)), utf8Stream, cancellationToken);
    }

    /// <summary>Asynchronously deserializes YAML from a stream using UTF-8 encoding and generated metadata from a serializer context.</summary>
    /// <typeparam name="T">The destination CLR type.</typeparam>
    /// <param name="utf8Stream">The source stream.</param>
    /// <param name="context">The source-generated serializer context.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The deserialized value.</returns>
    /// <remarks>
    /// The stream is read to its end into a pooled buffer, then the value is deserialized as the synchronous methods do. Set
    /// <see cref="YamlSerializerOptions.MaxInputLength"/> to limit the size of the buffer. The stream is not closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No generated metadata is available for <typeparamref name="T"/> in <paramref name="context"/>.</exception>
    /// <exception cref="YamlException">The input is not valid YAML, does not match the type, or exceeds a limit of the options.</exception>
    public static ValueTask<T?> DeserializeAsync<T>(Stream utf8Stream, YamlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(context);
        return DeserializeAsyncCore<T>(ResolveTypeInfo(context, typeof(T)), utf8Stream, cancellationToken);
    }

    /// <summary>Asynchronously deserializes YAML from a stream using UTF-8 encoding.</summary>
    /// <param name="utf8Stream">The source stream.</param>
    /// <param name="returnType">The destination CLR type.</param>
    /// <param name="options">The serializer options. If <see langword="null"/>, <see cref="YamlSerializerOptions.Default"/> is used.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The deserialized value.</returns>
    /// <remarks>
    /// The stream is read to its end into a pooled buffer, then the value is deserialized as the synchronous methods do. Set
    /// <see cref="YamlSerializerOptions.MaxInputLength"/> to limit the size of the buffer. The stream is not closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="returnType"/> is <see langword="null"/>.</exception>
    /// <exception cref="YamlException">The input is not valid YAML, does not match the type, or exceeds a limit of the options.</exception>
    public static ValueTask<object?> DeserializeAsync(Stream utf8Stream, Type returnType, YamlSerializerOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(returnType);
        return DeserializeAsyncCore(ResolveTypeInfo(options ?? YamlSerializerOptions.Default, returnType), utf8Stream, cancellationToken);
    }

    /// <summary>Asynchronously deserializes YAML from a stream using UTF-8 encoding and generated metadata from a serializer context.</summary>
    /// <param name="utf8Stream">The source stream.</param>
    /// <param name="returnType">The destination CLR type.</param>
    /// <param name="context">The source-generated serializer context.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The deserialized value.</returns>
    /// <remarks>
    /// The stream is read to its end into a pooled buffer, then the value is deserialized as the synchronous methods do. Set
    /// <see cref="YamlSerializerOptions.MaxInputLength"/> to limit the size of the buffer. The stream is not closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/>, <paramref name="returnType"/>, or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No generated metadata is available for <paramref name="returnType"/> in <paramref name="context"/>.</exception>
    /// <exception cref="YamlException">The input is not valid YAML, does not match the type, or exceeds a limit of the options.</exception>
    public static ValueTask<object?> DeserializeAsync(Stream utf8Stream, Type returnType, YamlSerializerContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(returnType);
        ArgumentNullException.ThrowIfNull(context);
        return DeserializeAsyncCore(ResolveTypeInfo(context, returnType), utf8Stream, cancellationToken);
    }

    /// <summary>Asynchronously deserializes YAML from a stream using UTF-8 encoding and explicit type metadata.</summary>
    /// <typeparam name="T">The destination CLR type.</typeparam>
    /// <param name="utf8Stream">The source stream.</param>
    /// <param name="typeInfo">The metadata used for deserialization.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The deserialized value.</returns>
    /// <remarks>
    /// The stream is read to its end into a pooled buffer, then the value is deserialized as the synchronous methods do. Set
    /// <see cref="YamlSerializerOptions.MaxInputLength"/> to limit the size of the buffer. The stream is not closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="typeInfo"/> is <see langword="null"/>.</exception>
    /// <exception cref="YamlException">The input is not valid YAML, does not match the type, or exceeds a limit of the options.</exception>
    public static ValueTask<T?> DeserializeAsync<T>(Stream utf8Stream, YamlTypeInfo<T> typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeAsyncCore<T>(typeInfo, utf8Stream, cancellationToken);
    }

    /// <summary>Asynchronously deserializes YAML from a stream using UTF-8 encoding and explicit type metadata.</summary>
    /// <param name="utf8Stream">The source stream.</param>
    /// <param name="typeInfo">The metadata used for deserialization.</param>
    /// <param name="cancellationToken">A token to cancel the read.</param>
    /// <returns>The deserialized value.</returns>
    /// <remarks>
    /// The stream is read to its end into a pooled buffer, then the value is deserialized as the synchronous methods do. Set
    /// <see cref="YamlSerializerOptions.MaxInputLength"/> to limit the size of the buffer. The stream is not closed.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="utf8Stream"/> or <paramref name="typeInfo"/> is <see langword="null"/>.</exception>
    /// <exception cref="YamlException">The input is not valid YAML, does not match the type, or exceeds a limit of the options.</exception>
    public static ValueTask<object?> DeserializeAsync(Stream utf8Stream, YamlTypeInfo typeInfo, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeAsyncCore(typeInfo, utf8Stream, cancellationToken);
    }

    private static async ValueTask<T?> DeserializeAsyncCore<T>(YamlTypeInfo typeInfo, Stream utf8Stream, CancellationToken cancellationToken)
    {
        using var content = await ReadToEndAsync(utf8Stream, typeInfo.Options, cancellationToken).ConfigureAwait(false);
        return DeserializeAs<T>(typeInfo, content.Stream);
    }

    private static async ValueTask<object?> DeserializeAsyncCore(YamlTypeInfo typeInfo, Stream utf8Stream, CancellationToken cancellationToken)
    {
        using var content = await ReadToEndAsync(utf8Stream, typeInfo.Options, cancellationToken).ConfigureAwait(false);
        return DeserializeCore(typeInfo, content.Stream);
    }

    private static async ValueTask<PooledContent> ReadToEndAsync(Stream stream, YamlSerializerOptions options, CancellationToken cancellationToken)
    {
        var capacity = stream.CanSeek ? (int)Math.Clamp(stream.Length - stream.Position + 1, 1, AsyncReadMaxInitialCapacity) : AsyncReadBufferSize;
        var buffer = ArrayPool<byte>.Shared.Rent(capacity);
        var length = 0;
        try
        {
            while (true)
            {
                if (length == buffer.Length)
                {
                    var larger = ArrayPool<byte>.Shared.Rent((int)Math.Min(buffer.Length * 2L, Array.MaxLength));
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = larger;
                }

                var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    return new PooledContent(buffer, length);

                length += read;
                CheckEncodedLength(buffer.AsSpan(0, length), options);
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    // The limit is in UTF-8 bytes: a character of a UTF-16 or UTF-32 stream takes at most four times as many bytes, and the
    // exact length is checked when the text is converted
    private static void CheckEncodedLength(ReadOnlySpan<byte> content, YamlSerializerOptions options)
    {
        // The first reads can return a part of the byte order mark. An input that ends there is checked when it is converted.
        if (options.MaxInputLength == 0 || content.Length < 4)
            return;

        var prefix = content[..4];
        long length = content.Length;
        if (Utf8YamlTokenSource.GetUnicodeEncoding(prefix) is { } encoding)
        {
            length = (length - encoding.Preamble.Length) / 4;
        }
        else if (prefix.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            length -= 3;
        }

        options.ReaderOptions.CheckInputLength(length, options.SourceName);
    }

    private readonly struct PooledContent(byte[] buffer, int length) : IDisposable
    {
        public Stream Stream { get; } = new MemoryStream(buffer, 0, length, writable: false);

        public void Dispose() => ArrayPool<byte>.Shared.Return(buffer);
    }
}
