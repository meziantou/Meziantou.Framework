using System.Text.Json.Serialization;

namespace Meziantou.Framework.ChromiumTracing;

/// <summary>Base class for memory dump events.</summary>
public closed class ChromiumTracingMemoryDumpEvent : ChromiumTracingEvent
{
    /// <summary>Gets or sets the identifier of the memory dump. The events that describe the same dump, for instance one per process, have the same identifier. The trace viewers ignore a process memory dump without an identifier.</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }
}
