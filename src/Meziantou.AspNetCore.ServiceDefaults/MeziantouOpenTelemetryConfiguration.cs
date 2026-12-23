using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Meziantou.AspNetCore.ServiceDefaults;

public sealed class MeziantouOpenTelemetryConfiguration
{
    /// <summary>
    /// Gets or sets whether the OTLP exporter is added when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set.
    /// Set it to <see langword="false"/> when the application adds the exporter itself.
    /// </summary>
    public bool UseOtlpExporter { get; set; } = true;

    public Action<OpenTelemetryLoggerOptions>? ConfigureLogging { get; set; }
    public Action<MeterProviderBuilder>? ConfigureMetrics { get; set; }
    public Action<TracerProviderBuilder>? ConfigureTracing { get; set; }
}
