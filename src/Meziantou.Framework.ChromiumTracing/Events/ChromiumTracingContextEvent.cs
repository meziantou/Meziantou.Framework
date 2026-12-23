using System.Text.Json.Serialization;

namespace Meziantou.Framework.ChromiumTracing;

/// <summary>Base class for context events that track nested scopes.</summary>
public closed class ChromiumTracingContextEvent : ChromiumTracingEvent
{
    /// <summary>Gets or sets the identifier of the context, which is the <see cref="ChromiumTracingObjectEvent.Id"/> of the object that describes it. The begin and end events of a context have the same identifier and name.</summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }
}
