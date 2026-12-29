using System.Collections.Concurrent;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>What the updaters share for the time of a command.</summary>
internal sealed class UpdaterContext
{
    // A client keeps its connections open, so a client is only shared by the requests with the same allowed addresses
    private readonly ConcurrentDictionary<AddressKinds, RegistryHttpClient> _restrictedHttpClients = new();

    public UpdaterContext(CommandDiagnostics diagnostics, UpdaterServices? services = null)
    {
        Services = services ?? new UpdaterServices();
        Diagnostics = diagnostics;
        HttpClient = CreateRegistryHttpClient(Services.HttpClient);
    }

    public UpdaterServices Services { get; }

    public CommandDiagnostics Diagnostics { get; }

    public RegistryHttpClient HttpClient { get; }

    public int MinimumAge { get; init; }

    public ConfigurationFilePolicy ConfigurationFilePolicy { get; init; } = ConfigurationFilePolicy.Strict;

    /// <summary>Gets a client that only connects to some addresses.</summary>
    public RegistryHttpClient GetHttpClient(AddressKinds allowedAddresses)
    {
        if (allowedAddresses is AddressKinds.All)
            return HttpClient;

        return _restrictedHttpClients.GetOrAdd(allowedAddresses, allowedAddresses => CreateRegistryHttpClient(Services.CreateRestrictedHttpClient(allowedAddresses, Services.ResolveHost)));
    }

    private RegistryHttpClient CreateRegistryHttpClient(HttpClient httpClient) => new(httpClient, Services.RequestTimeout, Services.MaxResponseLength);
}
