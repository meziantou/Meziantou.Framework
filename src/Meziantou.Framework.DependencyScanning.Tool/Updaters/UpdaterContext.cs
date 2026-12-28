namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>What the updaters share for the time of a command.</summary>
internal sealed class UpdaterContext
{
    public UpdaterContext(CommandDiagnostics diagnostics, UpdaterServices? services = null)
    {
        Services = services ?? new UpdaterServices();
        Diagnostics = diagnostics;
        HttpClient = new RegistryHttpClient(Services.HttpClient, Services.RequestTimeout, Services.MaxResponseLength);
    }

    public UpdaterServices Services { get; }

    public CommandDiagnostics Diagnostics { get; }

    public RegistryHttpClient HttpClient { get; }

    public int MinimumAge { get; init; }

    public ConfigurationFilePolicy ConfigurationFilePolicy { get; init; } = ConfigurationFilePolicy.Strict;
}
