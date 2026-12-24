using System.Text.Json.Serialization;

namespace Meziantou.Framework.ChromiumTracing;

/// <summary>Represents a snapshot of an object's state at a specific point in time.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.ChromiumTracing.Tests/WriterTests.cs" ref:region="ChromiumTracingObjectSnapshotEvent_Example" ref:dedent="true">
/// await using var writer = ChromiumTracingWriter.Create("trace.json");
/// await writer.WriteEventAsync(new ChromiumTracingObjectSnapshotEvent
/// {
///     Name = "MyObject",
///     Category = "objects",
///     Timestamp = DateTimeOffset.UtcNow,
///     Id = "obj-1",
///     ProcessId = Environment.ProcessId,
///     Snapshot = new Dictionary&lt;string, object?&gt;(StringComparer.Ordinal)
///     {
///         ["state"] = "active",
///     },
/// });
/// </code>
/// </example>
public sealed class ChromiumTracingObjectSnapshotEvent : ChromiumTracingObjectEvent
{
    private const string SnapshotArgumentName = "snapshot";

    private IReadOnlyDictionary<string, object?>? _arguments;

    [JsonPropertyName("ph")]
    public override string Type => "O";

    /// <summary>
    /// Gets or sets the state of the object, usually a dictionary with its properties. It is written as the argument <c>snapshot</c>,
    /// the only one that the trace viewers read: they ignore a snapshot event without it.
    /// </summary>
    [JsonIgnore]
    public object? Snapshot { get; set; }

    /// <summary>Gets or sets additional arguments or metadata associated with the event. The returned arguments include the <see cref="Snapshot"/> when it is set.</summary>
    [JsonPropertyName("args")]
    public override IReadOnlyDictionary<string, object?>? Arguments
    {
        get
        {
            if (Snapshot is null)
                return _arguments;

            var arguments = _arguments is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : new Dictionary<string, object?>(_arguments, StringComparer.Ordinal);
            arguments[SnapshotArgumentName] = Snapshot;
            return arguments;
        }
        set => _arguments = value;
    }
}
