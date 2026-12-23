using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Meziantou.AspNetCore.ServiceDefaults;

/// <summary>A check that passes when the process can answer.</summary>
internal sealed class SelfHealthCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(HealthCheckResult.Healthy());
    }
}
