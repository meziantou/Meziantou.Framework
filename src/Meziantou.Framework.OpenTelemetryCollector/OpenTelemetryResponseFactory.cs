using System.Text;
using Google.Rpc;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector;

internal static class OpenTelemetryResponseFactory
{
    private const int MaxErrorMessageLength = 1024;

    /// <summary>Creates the response of a request that is refused, as required by the OTLP/HTTP specification.</summary>
    /// <remarks>The specification does not use the code of the status.</remarks>
    public static Status CreateErrorStatus(string message)
    {
        // The message can quote a part of the request, which has any length
        if (message.Length > MaxErrorMessageLength)
        {
            message = string.Concat(message.AsSpan(0, MaxErrorMessageLength), "...");
        }

        // The formatters refuse the surrogates that are not in a pair: they are replaced
        return new Status { Message = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(message)) };
    }

    public static ExportLogsServiceResponse CreateLogsResponse(OpenTelemetryPartialSuccess partialSuccess)
    {
        var response = new ExportLogsServiceResponse();
        if (partialSuccess.TryGetResult(out var rejectedCount, out var errorMessage))
        {
            response.PartialSuccess = new ExportLogsPartialSuccess
            {
                RejectedLogRecords = rejectedCount,
                ErrorMessage = errorMessage,
            };
        }

        return response;
    }

    public static ExportTraceServiceResponse CreateTracesResponse(OpenTelemetryPartialSuccess partialSuccess)
    {
        var response = new ExportTraceServiceResponse();
        if (partialSuccess.TryGetResult(out var rejectedCount, out var errorMessage))
        {
            response.PartialSuccess = new ExportTracePartialSuccess
            {
                RejectedSpans = rejectedCount,
                ErrorMessage = errorMessage,
            };
        }

        return response;
    }

    public static ExportMetricsServiceResponse CreateMetricsResponse(OpenTelemetryPartialSuccess partialSuccess)
    {
        var response = new ExportMetricsServiceResponse();
        if (partialSuccess.TryGetResult(out var rejectedCount, out var errorMessage))
        {
            response.PartialSuccess = new ExportMetricsPartialSuccess
            {
                RejectedDataPoints = rejectedCount,
                ErrorMessage = errorMessage,
            };
        }

        return response;
    }
}
