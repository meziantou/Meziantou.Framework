using System.Text;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;

namespace Meziantou.Framework.OpenTelemetryCollector;

/// <summary>Writes an OTLP response using the same encoding as the request, as required by the OTLP/HTTP specification.</summary>
internal sealed class OpenTelemetryProtoResult<TResponse>(TResponse message, OpenTelemetryPayloadFormat format, int statusCode = StatusCodes.Status200OK) : IResult
    where TResponse : class, IMessage<TResponse>
{
    public Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var body = GetBody();
        httpContext.Response.StatusCode = statusCode;
        httpContext.Response.ContentType = format is OpenTelemetryPayloadFormat.Json ? OpenTelemetryHttpPayload.JsonContentType : OpenTelemetryHttpPayload.ProtobufContentType;
        httpContext.Response.ContentLength = body.Length;
        return httpContext.Response.Body.WriteAsync(body, httpContext.RequestAborted).AsTask();
    }

    internal byte[] GetBody()
    {
        return format is OpenTelemetryPayloadFormat.Json ? Encoding.UTF8.GetBytes(JsonFormatter.Default.Format(message)) : message.ToByteArray();
    }
}
