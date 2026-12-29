using System.Net;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>The services of the environment that the updaters use, so that the tests can replace them.</summary>
internal sealed class UpdaterServices
{
    public HttpClient HttpClient { get; init; } = SharedHttpClient.InstanceWithAutoRedirect;

    /// <summary>Gets the function that creates a client that only connects to some addresses.</summary>
    public Func<AddressKinds, Func<string, CancellationToken, Task<IPAddress[]>>, HttpClient> CreateRestrictedHttpClient { get; init; } = static (allowedAddresses, resolveHost) => RegistryTokenService.CreateHttpClient(allowedAddresses, resolveHost);

    /// <summary>Gets the time limit of a request, including the download of its body.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>Gets the maximum length of a response, once it is decompressed. The largest packages of the npm registry take about 80 MB.</summary>
    public long MaxResponseLength { get; init; } = 256 * 1024 * 1024;

    /// <summary>Gets the function that finds the addresses of a host.</summary>
    public Func<string, CancellationToken, Task<IPAddress[]>> ResolveHost { get; init; } = Dns.GetHostAddressesAsync;

    public IProcessFactory ProcessFactory { get; init; } = new PathProcessFactory(ProcessWrapper.DefaultProcessFactory);

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
