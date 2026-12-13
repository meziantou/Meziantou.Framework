#if NET11_0_OR_GREATER
using System.Diagnostics;
using OpenTelemetry;

namespace Meziantou.AspNetCore.ServiceDefaults;

/// <summary>Prevents the requests to the health endpoints from being exported.</summary>
internal sealed class HealthEndpointsActivityFilter : BaseProcessor<Activity>
{
    public override void OnStart(Activity data)
    {
        if (data.OperationName is not "Microsoft.AspNetCore.Hosting.HttpRequestIn")
            return;

        if (data.GetTagItem("url.path") is not string path)
            return;

        if (path.Equals("/health", StringComparison.OrdinalIgnoreCase) || path.Equals("/alive", StringComparison.OrdinalIgnoreCase))
        {
            // The activity is not exported, and the parent-based sampler drops the activities created while processing the request
            data.IsAllDataRequested = false;
            data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }
    }
}
#endif
