using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Meziantou.Extensions.Logging.InMemory;

/// <summary>Represents a log entry captured by an in-memory logger.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Extensions.Logging.InMemory.Tests/InMemoryLoggerTests.cs" ref:region="InMemoryLogEntry_Example" ref:dedent="true">
/// var logger = InMemoryLogger.CreateLogger("sample");
/// logger.LogInformation("User {UserId} logged in", 123);
///
/// var log = logger.Logs.Informations.Single();
/// Assert.Equal("User 123 logged in", log.Message);
/// Assert.True(log.TryGetParameterValue("UserId", out var userId));
/// Assert.Equal(123, userId);
/// </code>
/// </example>
public sealed class InMemoryLogEntry
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        // The entries are only shown to people, so show the values as they are
        RespectNullableAnnotations = false,
        RespectRequiredConstructorParameters = false,
        Converters = { new TaskJsonConverterFactory() },
    };

    internal InMemoryLogEntry(DateTimeOffset createdAt, string? category, LogLevel logLevel, EventId eventId, IReadOnlyList<object?> scopes, object? state, Exception? exception, string message)
    {
        Category = category;
        LogLevel = logLevel;
        EventId = eventId;
        Scopes = scopes;
        State = state;
        Exception = exception;
        Message = message;
        CreatedAt = createdAt;
    }

    /// <summary>Gets the timestamp when the log entry was created.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets the logger category name.</summary>
    public string? Category { get; }

    /// <summary>Gets the log level.</summary>
    public LogLevel LogLevel { get; }

    /// <summary>Gets the event identifier.</summary>
    public EventId EventId { get; }

    /// <summary>Gets the list of scopes active when the log entry was created.</summary>
    public IReadOnlyList<object?> Scopes { get; }

    /// <summary>Gets the state object associated with the log entry.</summary>
    /// <remarks>
    /// Some callers reuse the state for the next message, so when it is a class that enumerates key/value pairs, this is a copy of the pairs:
    /// a <see cref="List{T}"/>, a <see cref="Dictionary{TKey, TValue}"/> or an array when the state has this type, and an array for the other classes.
    /// The structures, such as the state of a message template, are not copied.
    /// </remarks>
    public object? State { get; }

    /// <summary>Gets the exception associated with the log entry.</summary>
    public Exception? Exception { get; }

    /// <summary>Gets the formatted log message.</summary>
    public string Message { get; }

    public override string ToString()
    {
        var sb = new StringBuilder();
        if (Category is not null)
        {
            sb.Append('[').Append(Category).Append("] ");
        }

        sb.Append(LogLevel);

        // The equality of EventId ignores the name
        if (EventId.Id is not 0 || !string.IsNullOrEmpty(EventId.Name))
        {
            sb.Append(" (");
            sb.Append(EventId.Id);
            if (!string.IsNullOrEmpty(EventId.Name))
            {
                sb.Append(' ').Append(EventId.Name);
            }

            sb.Append(')');
        }

        sb.Append(": ");
        sb.Append(Message);
        if (Exception is not null)
        {
            sb.Append('\n').Append(Exception);
        }

        if (State is not null)
        {
            sb.Append("\n  => ").Append(Serialize(State));
        }

        foreach (var scope in Scopes)
        {
            sb.Append("\n  => ").Append(Serialize(scope));
        }

        return sb.ToString();
    }

    // ToString is the diagnostic surface of this type: it ends up in assertion messages and in the
    // debugger, so it must never throw. JsonSerializer rejects plenty of values that are perfectly
    // ordinary to log (Type, delegates, reference cycles), hence the fallback to the value's own
    // representation instead of letting the exception escape.
    private static string Serialize(object? value)
    {
        if (value is null)
            return "null";

        try
        {
            return JsonSerializer.Serialize(value, SerializerOptions);
        }
        catch (Exception)
        {
            try
            {
                return value.ToString() ?? value.GetType().ToString();
            }
            catch (Exception)
            {
                return value.GetType().ToString();
            }
        }
    }

    /// <summary>Tries to retrieve the first parameter value with the specified name from the state or scopes.</summary>
    /// <param name="name">The parameter name to search for.</param>
    /// <param name="value">When this method returns, contains the parameter value if found; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if a parameter with the specified name was found; otherwise, <see langword="false"/>.</returns>
    public bool TryGetParameterValue(string name, out object? value)
    {
        if (TryGetValue(State, name, out value))
            return true;

        foreach (var scope in Scopes)
        {
            if (TryGetValue(scope, name, out value))
                return true;
        }

        value = null;
        return false;
    }

    /// <summary>Gets all parameter values with the specified name from the state and scopes.</summary>
    /// <param name="name">The parameter name to search for.</param>
    /// <returns>An enumerable of all matching parameter values.</returns>
    public IEnumerable<object?> GetAllParameterValues(string name)
    {
        if (TryGetValue(State, name, out var value))
            yield return value;

        foreach (var scope in Scopes)
        {
            if (TryGetValue(scope, name, out value))
                yield return value;
        }
    }

    private static bool TryGetValue(object? owner, string name, out object? result)
    {
        switch (owner)
        {
            case null:
                result = null;
                return false;

            // Most states and scopes (such as FormattedLogValues) are indexable, so avoid allocating an enumerator
            case IReadOnlyList<KeyValuePair<string, object?>> list:
                for (var i = 0; i < list.Count; i++)
                {
                    var item = list[i];
                    if (string.Equals(name, item.Key, StringComparison.Ordinal))
                    {
                        result = item.Value;
                        return true;
                    }
                }

                break;

            case IEnumerable<KeyValuePair<string, object?>> pairs:
                foreach (var item in pairs)
                {
                    if (string.Equals(name, item.Key, StringComparison.Ordinal))
                    {
                        result = item.Value;
                        return true;
                    }
                }

                break;

            // The value of the pairs has another type, such as in a Dictionary<string, string>
            case IEnumerable pairs when IsEnumerableOfPairs(pairs.GetType()):
                foreach (var item in pairs)
                {
                    if (item is not null && TryGetTypedPairValue(item, name, out result))
                        return true;
                }

                break;

            case not null when IsPair(owner.GetType()):
                return TryGetTypedPairValue(owner, name, out result);

            default:
                return TryGetPropertyValue(owner, name, out result);
        }

        result = null;
        return false;
    }

    private static bool IsPair(Type type)
    {
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>) && type.GenericTypeArguments[0] == typeof(string);
    }

    private static bool IsEnumerableOfPairs(Type type)
    {
        return type.GetInterfaces().Any(static item => item.IsGenericType && item.GetGenericTypeDefinition() == typeof(IEnumerable<>) && IsPair(item.GenericTypeArguments[0]));
    }

    private static bool TryGetTypedPairValue(object pair, string name, out object? result)
    {
        if (TryGetPropertyValue(pair, nameof(KeyValuePair<,>.Key), out var key) && key is string keyName && string.Equals(name, keyName, StringComparison.Ordinal))
            return TryGetPropertyValue(pair, nameof(KeyValuePair<,>.Value), out result);

        result = null;
        return false;
    }

    private static bool TryGetPropertyValue(object owner, string name, out object? result)
    {
        // GetProperty throws when several properties have the name, such as the overloads of an indexer
        foreach (var property in owner.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!string.Equals(name, property.Name, StringComparison.Ordinal) || !property.CanRead || property.GetIndexParameters().Length > 0)
                continue;

            try
            {
                result = property.GetValue(owner);
                return true;
            }
            catch (Exception ex) when (ex is TargetInvocationException or NotSupportedException)
            {
                // The property throws, or returns a ref struct
                break;
            }
        }

        result = null;
        return false;
    }

    /// <summary>Writes the tasks as text. By default, the serializer reads the Result property, which blocks until the task completes.</summary>
    private sealed class TaskJsonConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert)
        {
            return typeof(Task).IsAssignableFrom(typeToConvert)
                || typeToConvert == typeof(ValueTask)
                || (typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(ValueTask<>));
        }

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        {
            return (JsonConverter)Activator.CreateInstance(typeof(TaskJsonConverter<>).MakeGenericType(typeToConvert))!;
        }
    }

    private sealed class TaskJsonConverter<T> : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        // ValueTask<T>.ToString returns the result when the task is completed, and an empty string otherwise
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value?.ToString());
    }
}
