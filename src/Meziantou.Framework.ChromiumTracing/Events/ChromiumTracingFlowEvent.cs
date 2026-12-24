using System.Text.Json.Serialization;

namespace Meziantou.Framework.ChromiumTracing;

/// <summary>Base class for flow events that visualize the flow of control or data between events.</summary>
public closed class ChromiumTracingFlowEvent : ChromiumTracingEvent
{
    /// <summary>Gets or sets the identifier of the flow. The events of a flow have the same identifier, name and category.</summary>
    [JsonPropertyName("id")]
    public required int Id { get; set; }
}
