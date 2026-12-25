using System.Text.Json;
using Google.Protobuf;
using Google.Rpc;
using Meziantou.Framework.OpenTelemetryCollector.Abstractions.Grpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace Meziantou.Framework.OpenTelemetryCollector;

public static class OpenTelemetryEndpointRouteBuilderExtensions
{
    /// <summary>Maps the OTLP receiver endpoints configured in <see cref="OpenTelemetryReceiverOptions"/>.</summary>
    /// <returns>
    /// A builder that applies conventions to every mapped endpoint, so authorization, rate limiting or CORS can be
    /// attached to them: <c>app.MapOpenTelemetryReceiverEndpoints().RequireAuthorization()</c>.
    /// </returns>
    public static IEndpointConventionBuilder MapOpenTelemetryReceiverEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var options = endpoints.ServiceProvider.GetRequiredService<IOptions<OpenTelemetryReceiverOptions>>().Value;
        var builders = new List<IEndpointConventionBuilder>();

        if (options.HttpLogsEndpoint is not null)
        {
            builders.Add(endpoints.MapPost(options.HttpLogsEndpoint, (HttpRequest request, OpenTelemetryRequestPipeline pipeline, CancellationToken cancellationToken) =>
                HandleHttpRequestAsync(
                    request,
                    ExportLogsServiceRequest.Parser,
                    (context, payload, ct) => pipeline.HandleLogsAsync(context, payload, ct),
                    OpenTelemetryResponseFactory.CreateLogsResponse,
                    cancellationToken)));
        }

        if (options.HttpTracesEndpoint is not null)
        {
            builders.Add(endpoints.MapPost(options.HttpTracesEndpoint, (HttpRequest request, OpenTelemetryRequestPipeline pipeline, CancellationToken cancellationToken) =>
                HandleHttpRequestAsync(
                    request,
                    ExportTraceServiceRequest.Parser,
                    (context, payload, ct) => pipeline.HandleTracesAsync(context, payload, ct),
                    OpenTelemetryResponseFactory.CreateTracesResponse,
                    cancellationToken)));
        }

        if (options.HttpMetricsEndpoint is not null)
        {
            builders.Add(endpoints.MapPost(options.HttpMetricsEndpoint, (HttpRequest request, OpenTelemetryRequestPipeline pipeline, CancellationToken cancellationToken) =>
                HandleHttpRequestAsync(
                    request,
                    ExportMetricsServiceRequest.Parser,
                    (context, payload, ct) => pipeline.HandleMetricsAsync(context, payload, ct),
                    OpenTelemetryResponseFactory.CreateMetricsResponse,
                    cancellationToken)));
        }

        if (options.EnableGrpcEndpoints)
        {
            builders.Add(endpoints.MapGrpcService<OpenTelemetryLogsGrpcService>());
            builders.Add(endpoints.MapGrpcService<OpenTelemetryTracesGrpcService>());
            builders.Add(endpoints.MapGrpcService<OpenTelemetryMetricsGrpcService>());
        }

        return new OpenTelemetryEndpointConventionBuilder(builders);
    }

    private static async Task<IResult> HandleHttpRequestAsync<TRequest, TResponse>(
        HttpRequest request,
        MessageParser<TRequest> parser,
        Func<OpenTelemetryHandlerContext, TRequest, CancellationToken, ValueTask> handler,
        Func<OpenTelemetryPartialSuccess, TResponse> responseFactory,
        CancellationToken cancellationToken)
        where TRequest : class, IMessage<TRequest>, new()
        where TResponse : class, IMessage<TResponse>
    {
        if (!OpenTelemetryHttpPayload.TryGetPayloadFormat(request.ContentType, out var format))
        {
            return CreateError(StatusCodes.Status415UnsupportedMediaType, $"The content type '{request.ContentType}' is not supported. Use '{OpenTelemetryHttpPayload.ProtobufContentType}' or '{OpenTelemetryHttpPayload.JsonContentType}'.", format);
        }

        // The request decompression middleware removes the header when it supports the encoding
        if (IsEncoded(request.Headers.ContentEncoding))
        {
            request.HttpContext.Response.Headers[HeaderNames.AcceptEncoding] = "identity";
            return CreateError(
                StatusCodes.Status415UnsupportedMediaType,
                $"The content encoding '{request.Headers.ContentEncoding}' is not supported. To accept it, add the request decompression middleware to the receiver (services.AddRequestDecompression() and app.UseRequestDecompression()), with a provider that supports this encoding. Otherwise, disable the compression in the exporter.",
                format);
        }

        TRequest message;
        try
        {
            using var payload = await OpenTelemetryHttpPayload.ReadPayloadAsync(request, cancellationToken);
            message = OpenTelemetryHttpPayload.Parse(parser, format, payload.Span);
        }
        catch (Exception exception) when (exception is InvalidProtocolBufferException or InvalidJsonException or JsonException)
        {
            return CreateError(StatusCodes.Status400BadRequest, "The request body is not a valid OTLP message: " + exception.Message, format);
        }
        catch (InvalidDataException exception)
        {
            // Thrown by the request decompression middleware
            return CreateError(StatusCodes.Status400BadRequest, "The request body cannot be decompressed: " + exception.Message, format);
        }
        catch (BadHttpRequestException exception)
        {
            // Thrown by the server, for instance when the body is larger than its limit
            return CreateError(exception.StatusCode, "The request body cannot be read: " + exception.Message, format);
        }

        var partialSuccess = new OpenTelemetryPartialSuccess();
        var method = $"{request.Method} {request.Path}";
        var context = OpenTelemetryHandlerContext.CreateHttp(method, partialSuccess);
        await handler(context, message, cancellationToken);

        return new OpenTelemetryProtoResult<TResponse>(responseFactory(partialSuccess), format);
    }

    private static OpenTelemetryProtoResult<Status> CreateError(int statusCode, string message, OpenTelemetryPayloadFormat format)
    {
        return new OpenTelemetryProtoResult<Status>(OpenTelemetryResponseFactory.CreateErrorStatus(message), format, statusCode);
    }

    private static bool IsEncoded(StringValues contentEncoding)
    {
        foreach (var value in contentEncoding)
        {
            foreach (var range in value.AsSpan().Split(','))
            {
                var encoding = value.AsSpan()[range].Trim();
                if (!encoding.IsEmpty && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
