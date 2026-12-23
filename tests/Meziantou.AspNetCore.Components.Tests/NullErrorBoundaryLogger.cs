using Microsoft.AspNetCore.Components.Web;

namespace Meziantou.AspNetCore.Components.Tests;

/// <summary>The service that <see cref="ErrorBoundary"/> requires, which the hosting models of Blazor register.</summary>
internal sealed class NullErrorBoundaryLogger : IErrorBoundaryLogger
{
    public ValueTask LogErrorAsync(Exception exception) => ValueTask.CompletedTask;
}
