namespace Meziantou.Framework.OpenTelemetryCollector;

public enum OpenTelemetryTailBufferOverflowPolicy
{
    /// <summary>Drops all the spans of the trace, and the ones received later.</summary>
    DropWholeTrace,

    /// <summary>Keeps the root span and the newest spans.</summary>
    DropOldestSpans,

    /// <summary>Keeps the root span and the oldest spans.</summary>
    DropNewestSpans,
}
