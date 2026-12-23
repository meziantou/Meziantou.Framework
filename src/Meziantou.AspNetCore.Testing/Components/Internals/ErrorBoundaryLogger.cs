using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>Logs the exceptions handled by the <see cref="ErrorBoundary"/> components.</summary>
internal sealed partial class ErrorBoundaryLogger(ILogger<ErrorBoundary> logger) : IErrorBoundaryLogger
{
    public ValueTask LogErrorAsync(Exception exception)
    {
        LogUnhandledException(logger, exception.Message, exception);
        return ValueTask.CompletedTask;
    }

    [LoggerMessage(EventId = 100, Level = LogLevel.Error, Message = "Unhandled exception rendering component: {Message}")]
    private static partial void LogUnhandledException(ILogger logger, string message, Exception exception);
}
