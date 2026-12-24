using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;

namespace Meziantou.AspNetCore.ServiceDefaults;

/// <summary>Selects the endpoint of the application when it has the same route as a default endpoint.</summary>
/// <remarks>
/// A higher <see cref="RouteEndpoint.Order"/> on the default endpoints is not an option: any matching route of the
/// application, such as <c>/{slug}</c>, would then handle <c>/health</c>.
/// </remarks>
internal sealed class DefaultEndpointMatcherPolicy : MatcherPolicy, IEndpointSelectorPolicy
{
    // After the policies that exclude endpoints, such as the ones of the HTTP methods and of the hosts
    public override int Order => int.MaxValue;

    public static void AddMetadata(IEndpointConventionBuilder builder) => builder.WithMetadata(DefaultEndpointMetadata.Instance);

    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints)
    {
        if (endpoints.Count < 2)
            return false;

        foreach (var endpoint in endpoints)
        {
            if (IsDefaultEndpoint(endpoint))
                return true;
        }

        return false;
    }

    public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates.IsValidCandidate(i) && IsDefaultEndpoint(candidates[i].Endpoint) && HasApplicationEndpoint(candidates, candidates[i].Score))
            {
                candidates.SetValidity(i, value: false);
            }
        }

        return Task.CompletedTask;
    }

    // The candidates with the same score are ambiguous
    private static bool HasApplicationEndpoint(CandidateSet candidates, int score)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates.IsValidCandidate(i) && candidates[i].Score == score && !IsDefaultEndpoint(candidates[i].Endpoint))
                return true;
        }

        return false;
    }

    private static bool IsDefaultEndpoint(Endpoint endpoint) => endpoint.Metadata.GetMetadata<DefaultEndpointMetadata>() is not null;

    private sealed class DefaultEndpointMetadata
    {
        public static DefaultEndpointMetadata Instance { get; } = new();
    }
}
