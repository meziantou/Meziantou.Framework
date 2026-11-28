using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml;

public static partial class TomlSerializer
{
    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static byte[] SerializeToUtf8Bytes<T>(T value, TomlSerializerOptions? options = null)
    {
        var typeInfo = ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T));
        return SerializeToUtf8Bytes((object?)value, typeInfo);
    }

    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes using generated metadata from a serializer context.
    /// </summary>
    public static byte[] SerializeToUtf8Bytes<T>(T value, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return SerializeToUtf8Bytes((object?)value, ResolveTypeInfo(context, typeof(T)));
    }

    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes using explicit metadata.
    /// </summary>
    public static byte[] SerializeToUtf8Bytes<T>(T value, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return SerializeToUtf8Bytes((object?)value, (TomlTypeInfo)typeInfo);
    }

    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes using explicit metadata.
    /// </summary>
    public static byte[] SerializeToUtf8Bytes(object? value, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return WriteToUtf8Bytes(writer => Serialize(writer, value, typeInfo));
    }

    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes to a buffer writer.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static void Serialize<T>(IBufferWriter<byte> utf8Destination, T value, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Destination);
        var typeInfo = ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T));
        Serialize(utf8Destination, (object?)value, typeInfo);
    }

    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes to a buffer writer using generated metadata from a serializer context.
    /// </summary>
    public static void Serialize<T>(IBufferWriter<byte> utf8Destination, T value, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(utf8Destination);
        ArgumentNullException.ThrowIfNull(context);
        Serialize(utf8Destination, (object?)value, ResolveTypeInfo(context, typeof(T)));
    }

    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes to a buffer writer using explicit metadata.
    /// </summary>
    public static void Serialize<T>(IBufferWriter<byte> utf8Destination, T value, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        Serialize(utf8Destination, (object?)value, (TomlTypeInfo)typeInfo);
    }

    /// <summary>
    /// Serializes a value as UTF-8 TOML bytes to a buffer writer using explicit metadata.
    /// </summary>
    public static void Serialize(IBufferWriter<byte> utf8Destination, object? value, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(utf8Destination);
        ArgumentNullException.ThrowIfNull(typeInfo);
        WriteToBufferWriter(utf8Destination, writer => Serialize(writer, value, typeInfo));
    }

    /// <summary>
    /// Deserializes a UTF-8 TOML payload.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Toml, TomlSerializerOptions? options = null)
    {
        var typeInfo = ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T));
        return (T?)DeserializeUtf8(utf8Toml, typeInfo);
    }

    /// <summary>
    /// Deserializes a UTF-8 TOML payload using generated metadata from a serializer context.
    /// </summary>
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Toml, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (T?)DeserializeUtf8(utf8Toml, ResolveTypeInfo(context, typeof(T)));
    }

    /// <summary>
    /// Deserializes a UTF-8 TOML payload using explicit metadata.
    /// </summary>
    public static T? Deserialize<T>(ReadOnlySpan<byte> utf8Toml, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return (T?)DeserializeUtf8(utf8Toml, typeInfo);
    }

    /// <summary>
    /// Deserializes a UTF-8 TOML payload using explicit metadata.
    /// </summary>
    public static object? Deserialize(ReadOnlySpan<byte> utf8Toml, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeUtf8(utf8Toml, typeInfo);
    }

    /// <summary>
    /// Attempts to deserialize a UTF-8 TOML payload using explicit metadata.
    /// </summary>
    /// <returns><see langword="true"/> when the payload is valid TOML and the value was read; otherwise <see langword="false"/>.</returns>
    public static bool TryDeserialize<T>(ReadOnlySpan<byte> utf8Toml, TomlTypeInfo<T> typeInfo, [NotNullWhen(true)] out T? value)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        try
        {
            value = (T?)DeserializeUtf8(utf8Toml, typeInfo, recoverValueErrors: false);
            return value is not null;
        }
        catch (TomlException ex) when (!ex.IsConfigurationError)
        {
            value = default;
            return false;
        }
    }

    /// <summary>
    /// Deserializes the root table of a <see cref="TomlDocument"/>. The document is not disposed.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(ReflectionBasedSerializationMessage)]
    public static T? Deserialize<T>(TomlDocument document, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var typeInfo = ResolveTypeInfo(options ?? TomlSerializerOptions.Default, typeof(T));
        return (T?)DeserializeDocument(document, typeInfo, ownsDocument: false);
    }

    /// <summary>
    /// Deserializes the root table of a <see cref="TomlDocument"/> using generated metadata from a serializer context. The document is not disposed.
    /// </summary>
    public static T? Deserialize<T>(TomlDocument document, TomlSerializerContext context)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);
        return (T?)DeserializeDocument(document, ResolveTypeInfo(context, typeof(T)), ownsDocument: false);
    }

    /// <summary>
    /// Deserializes the root table of a <see cref="TomlDocument"/> using explicit metadata. The document is not disposed.
    /// </summary>
    public static T? Deserialize<T>(TomlDocument document, TomlTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return (T?)DeserializeDocument(document, typeInfo, ownsDocument: false);
    }

    /// <summary>
    /// Deserializes the root table of a <see cref="TomlDocument"/> using explicit metadata. The document is not disposed.
    /// </summary>
    public static object? Deserialize(TomlDocument document, TomlTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeDocument(document, typeInfo, ownsDocument: false);
    }
}
