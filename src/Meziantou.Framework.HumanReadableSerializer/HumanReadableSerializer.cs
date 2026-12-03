namespace Meziantou.Framework.HumanReadable;

/// <summary>Serializes objects to a human-readable text format.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.HumanReadableSerializer.Tests/SerializerTests.cs" ref:region="HumanReadableSerializer_Serialize" ref:dedent="true">
/// var obj = new { Name = "John Doe", Age = 32 };
/// var output = HumanReadableSerializer.Serialize(obj);
/// Assert.Equal("Name: John Doe\nAge: 32", output);
/// </code>
/// </example>
public static class HumanReadableSerializer
{
    // Shared so that repeated calls without explicit options reuse the converter and member
    // caches. The instance is read-only and its caches are concurrent, so it is safe to share.
    private static readonly HumanReadableSerializerOptions DefaultOptions = CreateDefaultOptions();

    private static HumanReadableSerializerOptions CreateDefaultOptions()
    {
        var options = new HumanReadableSerializerOptions();
        options.MakeReadOnly();
        return options;
    }

    /// <summary>Serializes the specified value to a human-readable string.</summary>
    /// <param name="value">The value to serialize.</param>
    /// <param name="options">Options to control the serialization behavior.</param>
    /// <returns>A human-readable string representation of the value.</returns>
    public static string Serialize(object? value, HumanReadableSerializerOptions? options = null)
    {
        options ??= DefaultOptions;
        var writer = new HumanReadableTextWriter(options);
        Serialize(writer, value, value?.GetType() ?? typeof(object), options);
        return writer.ToString();
    }

    /// <summary>Serializes the specified value as the specified type to a human-readable string.</summary>
    /// <param name="value">The value to serialize.</param>
    /// <param name="type">The type to use for serialization.</param>
    /// <param name="options">Options to control the serialization behavior.</param>
    /// <returns>A human-readable string representation of the value.</returns>
    public static string Serialize(object? value, Type type, HumanReadableSerializerOptions? options = null)
    {
        if (value is null ? type.IsValueType && Nullable.GetUnderlyingType(type) is null : !type.IsAssignableFrom(value.GetType()))
            throw new ArgumentException($"The provided value cannot be assigned to type '{type.AssemblyQualifiedName}'", nameof(value));

        options ??= DefaultOptions;
        var writer = new HumanReadableTextWriter(options);
        Serialize(writer, value, type, options);
        return writer.ToString();
    }

    /// <summary>Serializes the specified value to the provided writer.</summary>
    /// <param name="writer">The writer to serialize to.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="type">The type to use for serialization.</param>
    /// <param name="options">Options to control the serialization behavior.</param>
    public static void Serialize(HumanReadableTextWriter writer, object? value, Type type, HumanReadableSerializerOptions options)
    {
        using (options.BeginScope())
        {
            // Converters can recurse without writing an object or an array (e.g. a converter forwarding to an inner value),
            // which MaxDepth does not detect. A cycle would then end with a StackOverflowException, which kills the process.
            writer.EnterValue();
            object? previousPendingValue = null;
            try
            {
                // A value already being written by one of its parents is a cycle
                if (!writer.TryBeginValue(value, out previousPendingValue))
                    return;

                var converter = options.GetConverter(type);
                converter.WriteValue(writer, value, type, options);
            }
            finally
            {
                writer.ExitValue(previousPendingValue);
            }
        }
    }

    /// <summary>Serializes the specified value to the provided writer.</summary>
    /// <typeparam name="T">The type of the value to serialize.</typeparam>
    /// <param name="writer">The writer to serialize to.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="options">Options to control the serialization behavior.</param>
    public static void Serialize<T>(HumanReadableTextWriter writer, T? value, HumanReadableSerializerOptions options)
    {
        Serialize(writer, value, value?.GetType() ?? typeof(T), options);
    }
}
