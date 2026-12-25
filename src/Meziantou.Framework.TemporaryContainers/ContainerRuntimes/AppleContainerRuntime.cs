using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>CLI dialect for Apple's <c>container</c> runtime (macOS). Best-effort: verified against the documented CLI, not executed in CI on non-macOS hosts.</summary>
internal sealed class AppleContainerRuntime : ExecutableContainerRuntime
{
    public AppleContainerRuntime(string name, string? executablePath = null)
        : base(name, executablePath)
    {
    }

    internal override string ExecutableName => "container";

    // 'container' is not a distinctive name: WSL containers installs a container.exe alias for wslc, which answers
    // the probe below and would then be driven with Apple's CLI dialect. Apple's runtime only exists on macOS, so
    // nothing else can legitimately claim the name there.
    public override Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default)
        => OperatingSystem.IsMacOS() ? base.IsSupportedAsync(cancellationToken) : Task.FromResult(false);

    // 'container --version' is answered by the CLI itself, so the probe has to go through the API server: listing the
    // containers is the cheapest command that does.
    internal override IReadOnlyList<string> BuildProbeArguments() => ["ls", "-q"];

    internal override bool SupportsImageCleanup => true;

    internal override bool LogsIncludeEarlierRuns => false;

    internal override bool LogsSeparateStreams => false;

    // 'container logs --follow' keeps running once the container exited
    internal override bool FollowedLogsEndWithTheContainer => false;

    internal override void PrepareDefinitionForCreate(ContainerDefinition definition)
    {
        // Apple's container runtime does not support random-port assignment, so a free host port has to be picked
        // here. This only runs when a container is actually created: an adopted container keeps the host ports it was
        // created with. The ports are picked again for every creation, since the previous ones may have been taken.
        definition.AllocatedHostPorts.Clear();
        foreach (var port in definition.Ports)
        {
            if (port.HostPort is null)
                definition.AllocatedHostPorts[port.Port] = port.Protocol is ContainerPortProtocol.Udp ? GetFreeUdpPort() : GetFreeTcpPort();
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static int GetFreeUdpPort()
    {
        using var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)client.Client.LocalEndPoint!).Port;
    }

    /// <summary>Apple's runtime binds the host ports when it starts the container, so a port picked when the container was created can have been taken by then.</summary>
    internal override bool IsHostPortConflict(Exception exception)
        => exception is ContainerRuntimeException runtimeException &&
           (runtimeException.StandardError?.Contains("Address already in use", StringComparison.OrdinalIgnoreCase) is true ||
            runtimeException.Message.Contains("Address already in use", StringComparison.OrdinalIgnoreCase));

    internal override async Task<string> PrepareImageAsync(ContainerDefinition definition, CancellationToken cancellationToken)
    {
        // Checked before the image is downloaded or built, which can take minutes
        await EnsureAliasesSupportedAsync(definition, cancellationToken).ConfigureAwait(false);

        switch (definition.Image)
        {
            case RegistryImage registry:
                IReadOnlyList<string> pullArguments = definition.Platform is { } platform ? ["image", "pull", "--platform", platform, registry.Name] : ["image", "pull", registry.Name];
                await EnsureRegistryImageAsync(["image", "inspect", registry.Name], pullArguments, registry.Name, definition.PullPolicy, definition.Logging.Logger, cancellationToken).ConfigureAwait(false);
                return registry.Name;

            case DockerfileImage dockerfile:
                return await BuildImageAsync(definition, dockerfile, cancellationToken).ConfigureAwait(false);

            case ArchiveImage archive:
                var loadResult = await Cli.RunBufferedAsync(["image", "load", "-i", archive.ArchivePath], cancellationToken).ConfigureAwait(false);
                // Apple's load output is not documented, so an unrecognised shape falls back to the raw output
                // rather than failing outright.
                return ContainerImageOutputParser.TryParseLoadedImage(loadResult.StandardOutput)
                    ?? loadResult.StandardOutput.Trim();

            case ExistingImage existing:
                return existing.ImageId;

            default:
                throw new NotSupportedException($"Image source '{definition.Image.GetType()}' is not supported.");
        }
    }

    private async Task<string> BuildImageAsync(ContainerDefinition definition, DockerfileImage dockerfile, CancellationToken cancellationToken)
    {
        string? temporaryDirectory = null;
        string? dockerfilePath = null;
        string? contextDirectory = null;
        try
        {
            // The build fails with "changes out of order" when an exception of the ignore file brings back a path below an
            // excluded directory (https://github.com/apple/container/issues/1800), so such a context is filtered here.
            var originalContextDirectory = Path.GetFullPath(dockerfile.ContextDirectory);
            var dockerfileName = Path.GetRelativePath(originalContextDirectory, Path.GetFullPath(dockerfile.DockerfilePath)).Replace('\\', '/');
            var ignore = await DockerIgnore.LoadAsync(originalContextDirectory, dockerfile.DockerfilePath, dockerfileName, cancellationToken).ConfigureAwait(false);
            if (ignore is { HasExceptions: true })
            {
                temporaryDirectory = PrivateTemporaryFile.CreateDirectory();
                contextDirectory = Path.Combine(temporaryDirectory, "context");
                Directory.CreateDirectory(contextDirectory);

                Action<string>? onSocketSkipped = definition.Logging.Logger is { } logger ? path => Log.SocketSkipped(logger, dockerfile.DockerfilePath, path) : null;
                await DockerApiTarArchive.CopyBuildContextAsync(originalContextDirectory, contextDirectory, ignore, onSocketSkipped, cancellationToken).ConfigureAwait(false);

                // The CLI reads the ignore file next to the Dockerfile instead of the one of the context. An empty one keeps
                // the ignore file in the context, where the Dockerfile can copy it, without applying its rules again.
                dockerfilePath = Path.Combine(temporaryDirectory, "Dockerfile");
                File.Copy(dockerfile.DockerfilePath, dockerfilePath);
                await File.WriteAllTextAsync(dockerfilePath + ".dockerignore", "", cancellationToken).ConfigureAwait(false);
            }

            // The labels are what the cleanup finds a built image by.
            var tag = ImageBuild.GetTag(definition, dockerfile);
            var args = ImageBuild.BuildCliArguments(definition, dockerfile, tag, includeLibraryLabels: true, dockerfilePath, contextDirectory);
            await Cli.RunBufferedAsync(args, cancellationToken, onOutput: ImageBuild.CreateOutputCallback(definition, dockerfile)).ConfigureAwait(false);
            return tag;
        }
        finally
        {
            if (temporaryDirectory is not null)
                PrivateTemporaryFile.DeleteDirectory(temporaryDirectory);
        }
    }

    /// <summary>Rejects an alias the CLI refuses: it must have a domain, its own or the default one of the CLI, which has none unless the user configures it.</summary>
    private async Task EnsureAliasesSupportedAsync(ContainerDefinition definition, CancellationToken cancellationToken)
    {
        var (primary, additional) = definition.Network.GetNetworkPlan();
        IEnumerable<string> aliases = [.. primary?.Aliases ?? [], .. additional.SelectMany(static attachment => attachment.Aliases)];
        if (aliases.FirstOrDefault(static alias => !alias.Contains('.', StringComparison.Ordinal)) is not { } alias)
            return;

        // When the CLI does not tell its default domain, it is left to accept or refuse the alias
        var (isKnown, domain) = await GetDefaultDnsDomainAsync(cancellationToken).ConfigureAwait(false);
        if (!isKnown || domain is not null)
            return;

        throw new NotSupportedException($"Apple's container runtime does not support the network alias '{alias}' without a DNS domain. Set the default domain ('domain' in the '[dns]' section of '~/.config/container/config.toml'), register it with 'sudo container system dns create <domain>', then restart the service with 'container system stop' and 'container system start'.");
    }

    /// <summary>Gets the domain the CLI adds to the names that have none. It is not known when the CLI does not report its properties.</summary>
    internal async Task<(bool IsKnown, string? Domain)> GetDefaultDnsDomainAsync(CancellationToken cancellationToken)
    {
        var result = await Cli.RunBufferedAsync(["system", "property", "list", "--format", "json"], cancellationToken, allowNonZero: true).ConfigureAwait(false);
        return result.ExitCode == 0 && TryParseDefaultDnsDomain(result.StandardOutput, out var domain) ? (true, domain) : (false, null);
    }

    /// <summary>Reads the default DNS domain out of the system properties. The domain is <see langword="null"/> when none is configured.</summary>
    /// <returns><see langword="false"/> when the output is not the one of the system properties.</returns>
    internal static bool TryParseDefaultDnsDomain(string output, out string? domain)
    {
        domain = null;
        try
        {
            if (JsonSerializer.Deserialize(output, AppleInspectJsonContext.Default.AppleSystemPropertiesDto) is not { } properties)
                return false;

            domain = string.IsNullOrWhiteSpace(properties.Dns?.Domain) ? null : properties.Dns.Domain;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // The serializer throws an ArgumentException for a text that is not valid UTF-16
            return false;
        }
    }

    /// <summary>Finds the container created with a reuse identifier by its label, like the other runtimes do. Looking it up by name would adopt any container that happens to have that name.</summary>
    internal override async Task<string?> FindReusableContainerAsync(string reuseId, CancellationToken cancellationToken)
    {
        var result = await Cli.RunBufferedAsync(["ls", "-a", "--format", "json"], cancellationToken).ConfigureAwait(false);
        foreach (var resource in ParseResources(result.StandardOutput, managedOnly: true))
        {
            if (resource.Labels.TryGetValue(ResourceLabels.ReuseId, out var value) && string.Equals(value, reuseId, StringComparison.Ordinal))
                return resource.Id;
        }

        return null;
    }

    internal override IReadOnlyList<string> BuildCreateArguments(ContainerDefinition definition, string imageRef, EnvironmentFile? environmentFile = null)
    {
        EnsureCreateOptionsSupported(definition);

        if (definition.Hostname is not null)
            throw new NotSupportedException("Apple's container runtime does not support setting the hostname: the container is named after its id.");

        var args = new List<string> { "create" };

        var name = definition.Name ?? (definition.ReuseId is { } reuseId ? ResourceNaming.GetReuseName(reuseId) : null);
        AddOption(args, "--name", name);
        AddNetworks(args, definition);
        AddOption(args, "--platform", definition.Platform);

        if (definition.Resources.ReadOnlyRootFilesystem)
            args.Add("--read-only");
        AddOption(args, "--user", definition.User);
        AddOption(args, "--workdir", definition.WorkingDirectory);

        if (definition.Resources.MemoryLimit is { } memory)
            AddOption(args, "--memory", memory.ToString(CultureInfo.InvariantCulture));

        if (definition.Resources.CpuLimit is { } cpu)
            AddOption(args, "--cpus", cpu.ToString(CultureInfo.InvariantCulture));

        if (definition.Resources.SharedMemorySize is { } sharedMemorySize)
            AddOption(args, "--shm-size", FormatSize(sharedMemorySize));

        foreach (var ulimit in definition.Resources.Ulimits)
            AddOption(args, "--ulimit", ulimit.Format());

        foreach (var capability in definition.CapAdd)
            AddOption(args, "--cap-add", capability);

        foreach (var capability in definition.CapDrop)
            AddOption(args, "--cap-drop", capability);

        foreach (var (labelName, labelValue) in ResourceLabels.Build(definition))
        {
            args.Add("--label");
            args.Add($"{labelName}={labelValue}");
        }

        EnvironmentFile.AddArguments(args, definition.Environment, environmentFile);

        foreach (var port in definition.Ports)
        {
            if (port.HostIp.Contains(':', StringComparison.Ordinal))
                throw new NotSupportedException($"Apple's container runtime cannot publish a port on the IPv6 address '{port.HostIp}'.");

            args.Add("--publish");
            args.Add(string.Create(CultureInfo.InvariantCulture, $"{port.HostIp}:{GetHostPort(port, definition)}:{port.Port}") + (port.Protocol is ContainerPortProtocol.Tcp ? "" : "/" + port.ProtocolName));
        }

        foreach (var mount in definition.Mounts)
            AppendMount(args, mount);

        var entrypoint = new List<string>(definition.Entrypoint);
        if (entrypoint.Count > 0)
            AddOption(args, "--entrypoint", entrypoint[0]);

        args.AddRange(definition.AdditionalCreateArguments);
        args.Add(imageRef);

        for (var i = 1; i < entrypoint.Count; i++)
            args.Add(entrypoint[i]);

        foreach (var token in definition.Command)
            args.Add(token);

        return args;
    }

    /// <summary>Rejects the options Apple's CLI has no flag for: silently dropping one would create a container that does not match its definition.</summary>
    private static void EnsureCreateOptionsSupported(ContainerDefinition definition)
    {
        if (definition.Privileged)
            throw new NotSupportedException("Apple's container runtime does not support privileged containers.");

        if (definition.ExtraHosts.Count > 0)
            throw new NotSupportedException("Apple's container runtime does not support extra hosts.");

        if (definition.ExposedPorts.Count > 0)
            throw new NotSupportedException("Apple's container runtime does not support exposing a port without publishing it.");

        if (definition.Healthcheck is not null)
            throw new NotSupportedException("Apple's container runtime does not support healthchecks.");

        if (definition.StopTimeout is not null || definition.StopSignal is not null)
            throw new NotSupportedException("Apple's container runtime does not support setting the stop timeout or the stop signal of a container.");
    }

    /// <summary>Adds every network the container joins: Apple's CLI takes them all at creation, each with its aliases.</summary>
    private static void AddNetworks(List<string> args, ContainerDefinition definition)
    {
        var (primary, additional) = definition.Network.GetNetworkPlan();
        if (primary is { } endpoint)
            AddNetwork(args, endpoint.Name ?? "default", endpoint.Aliases);

        foreach (var attachment in additional)
            AddNetwork(args, attachment.Network, attachment.Aliases);
    }

    private static void AddNetwork(List<string> args, string network, IReadOnlyList<string> aliases)
    {
        // The value is split on ',', without honouring quotes.
        EnsureDescriptorValue(network);
        var value = new StringBuilder(network);
        foreach (var alias in aliases)
        {
            EnsureDescriptorValue(alias);
            value.Append(",alias=").Append(alias);
        }

        args.Add("--network");
        args.Add(value.ToString());
    }

    /// <summary>Formats a size with the largest unit that represents it exactly, since the CLI takes sizes such as <c>64M</c>.</summary>
    private static string FormatSize(long bytes) => bytes switch
    {
        _ when bytes % (1024 * 1024 * 1024) == 0 => (bytes / (1024 * 1024 * 1024)).ToString(CultureInfo.InvariantCulture) + "G",
        _ when bytes % (1024 * 1024) == 0 => (bytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + "M",
        _ when bytes % 1024 == 0 => (bytes / 1024).ToString(CultureInfo.InvariantCulture) + "K",
        _ => bytes.ToString(CultureInfo.InvariantCulture),
    };

    // Every network is passed to the create command.
    internal override IReadOnlyList<ContainerNetworkAttachment> GetNetworksToConnectAfterCreate(ContainerDefinition definition) => [];

    internal override bool SupportsNetworks => true;

    internal override IReadOnlyList<string> BuildCreateNetworkArguments(NetworkDefinition definition, string name, string? instanceId = null)
    {
        if (definition.Driver is not null)
            throw new NotSupportedException("Apple's container runtime does not support network drivers.");

        var labels = ResourceLabels.Build(definition.Labels, definition.ReuseId, sessionOwned: true, definition.Identity);
        if (instanceId is not null)
            labels[ResourceLabels.Instance] = instanceId;

        var args = new List<string> { "network", "create" };
        if (definition.Internal)
            args.Add("--internal");

        foreach (var (labelName, labelValue) in labels)
        {
            args.Add("--label");
            args.Add($"{labelName}={labelValue}");
        }

        args.Add(name);
        return args;
    }

    internal override IReadOnlyList<string> BuildDeleteNetworkArguments(string name) => ["network", "delete", name];

    internal override IReadOnlyList<string> BuildNetworkInspectArguments(string name) => ["network", "inspect", name];

    // A network is reported in the same shape as a container: an id and a configuration that holds the labels.
    internal override IReadOnlyDictionary<string, string>? ParseNetworkLabels(string output)
        => ParseResources(output, managedOnly: false) is [var network, ..] ? network.Labels : null;

    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedNetworksAsync(CancellationToken cancellationToken)
    {
        var result = await Cli.RunBufferedAsync(["network", "ls", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return ParseManagedResources(result.StandardOutput);
    }

    private static int GetHostPort(ContainerPort port, ContainerDefinition definition)
        => port.HostPort ?? (definition.AllocatedHostPorts.TryGetValue(port.Port, out var allocated) ? allocated : port.Port);

    internal override IReadOnlyList<string> BuildCreateVolumeArguments(VolumeDefinition definition, string name, string? instanceId = null)
    {
        if (definition.Driver is not null)
            throw new NotSupportedException("Apple's container runtime does not support volume drivers.");

        var labels = ResourceLabels.Build(definition.Labels, definition.ReuseId, sessionOwned: true, definition.Identity);
        if (instanceId is not null)
            labels[ResourceLabels.Instance] = instanceId;

        var args = new List<string> { "volume", "create" };
        foreach (var (labelName, labelValue) in labels)
        {
            args.Add("--label");
            args.Add($"{labelName}={labelValue}");
        }

        foreach (var (optionName, optionValue) in definition.DriverOptions)
        {
            args.Add("--opt");
            args.Add($"{optionName}={optionValue}");
        }

        args.Add(name);
        return args;
    }

    // Apple's CLI has no label filter, so everything is listed and filtered here. Both listings report the same shape
    // as 'inspect', labels included, which spares an inspect per resource. A listing that fails is reported, rather
    // than read as an empty daemon.
    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedContainersAsync(CancellationToken cancellationToken)
    {
        var result = await Cli.RunBufferedAsync(["ls", "-a", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return ParseManagedResources(result.StandardOutput);
    }

    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedVolumesAsync(CancellationToken cancellationToken)
    {
        var result = await Cli.RunBufferedAsync(["volume", "ls", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return ParseManagedResources(result.StandardOutput);
    }

    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedImagesAsync(CancellationToken cancellationToken)
    {
        var result = await Cli.RunBufferedAsync(["image", "list", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return ParseManagedImages(result.StandardOutput);
    }

    internal static IReadOnlyList<ManagedResource> ParseManagedResources(string output) => ParseResources(output, managedOnly: true);

    private static List<ManagedResource> ParseResources(string output, bool managedOnly)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        AppleInspectResult[]? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(output, AppleInspectJsonContext.Default.AppleInspectResultArray);
        }
        catch (JsonException)
        {
            return [];
        }

        if (parsed is null)
            return [];

        var resources = new List<ManagedResource>();
        foreach (var item in parsed)
        {
            var labels = item.Configuration?.Labels ?? new Dictionary<string, string>(StringComparer.Ordinal);
            if (managedOnly && !labels.ContainsKey(ResourceLabels.Managed))
                continue;

            var id = item.Id ?? item.Configuration?.Id;
            if (!string.IsNullOrEmpty(id))
                resources.Add(new ManagedResource(id, labels));
        }

        return resources;
    }

    /// <summary>Reads the images this library built out of an image listing. An image is named by its reference, which is what the runtime deletes it by.</summary>
    internal static IReadOnlyList<ManagedResource> ParseManagedImages(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return [];

        AppleImageDto[]? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(output, AppleInspectJsonContext.Default.AppleImageDtoArray);
        }
        catch (JsonException)
        {
            return [];
        }

        var resources = new List<ManagedResource>();
        foreach (var image in parsed ?? [])
        {
            if (image.Configuration?.Name is not { Length: > 0 } name)
                continue;

            var labels = image.Variants?.Select(static variant => variant.Config?.Config?.Labels).FirstOrDefault(static labels => labels?.ContainsKey(ResourceLabels.Managed) is true);
            if (labels is not null)
                resources.Add(new ManagedResource(name, labels));
        }

        return resources;
    }

    internal override IReadOnlyDictionary<string, string>? ParseVolumeLabels(string output)
        => ParseResources(output, managedOnly: false) is [var volume, ..] ? volume.Labels : null;

    internal override IReadOnlyList<string> BuildDeleteVolumeArguments(string name) => ["volume", "delete", name];

    internal override IReadOnlyList<string> BuildVolumeExistsArguments(string name) => ["volume", "inspect", name];

    internal override IReadOnlyList<string> BuildDeleteImageArguments(string image) => ["image", "delete", image];

    internal override IReadOnlyList<string> BuildStartArguments(string id) => ["start", id];

    internal override IReadOnlyList<string> BuildStopArguments(string id) => ["stop", id];

    internal override IReadOnlyList<string> BuildKillArguments(string id) => ["kill", id];

    internal override IReadOnlyList<string> BuildRemoveArguments(string id) => ["delete", "--force", id];

    internal override IReadOnlyList<string> BuildExistsArguments(string id) => ["inspect", id];

    internal override IReadOnlyList<string> BuildInspectArguments(string id) => ["inspect", id];

    /// <remarks>The CLI does not record when an entry was written, so <see cref="ContainerLogsOptions.Since"/> and <see cref="ContainerLogsOptions.Until"/> are refused before the arguments are built.</remarks>
    internal override IReadOnlyList<string> BuildLogsArguments(string id, ContainerLogsOptions options)
    {
        var args = new List<string> { "logs" };
        if (options.Follow)
            args.Add("--follow");

        if (options.Tail is { } tail)
        {
            args.Add("-n");
            args.Add(tail.ToString(CultureInfo.InvariantCulture));
        }

        args.Add(id);
        return args;
    }

    internal override IReadOnlyList<string> BuildExecArguments(string id, ExecOptions options, EnvironmentFile? environmentFile = null)
    {
        if (options.Privileged)
            throw new NotSupportedException("Apple's container runtime does not support privileged commands.");

        var args = new List<string> { "exec" };
        if (options.StandardInput is not null)
            args.Add("-i");

        if (options.Tty)
            args.Add("-t");

        if (options.Detach)
            args.Add("-d");

        if (options.WorkingDirectory is not null)
        {
            args.Add("--workdir");
            args.Add(options.WorkingDirectory);
        }

        if (options.User is not null)
        {
            args.Add("--user");
            args.Add(options.User);
        }

        EnvironmentFile.AddArguments(args, options.Environment, environmentFile);

        args.Add(id);
        args.AddRange(options.Command);
        return args;
    }

    internal override IReadOnlyList<string> BuildCopyToContainerArguments(string id, string source, string destination)
        => ["copy", source, $"{id}:{destination}"];

    internal override IReadOnlyList<string> BuildCopyFromContainerArguments(string id, string source, string destination)
        => ["copy", $"{id}:{source}", destination];

    /// <remarks>The CLI keeps the permissions of the files of a directory, but not the ones of a file that is copied on its own.</remarks>
    internal override async Task CopyToContainerAsync(string id, string source, string destination, CancellationToken cancellationToken)
    {
        await base.CopyToContainerAsync(id, source, destination, cancellationToken).ConfigureAwait(false);
        if (!File.Exists(source))
            return;

        // The CLI creates a file with the regular permissions, so an image without a shell only matters for the other ones
        var mode = DockerApiTarArchive.GetFileMode(source);
        var result = await ContainerFileCommands.SetFileModeAsync(this, id, destination, Path.GetFileName(source), mode, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0 && mode != DockerApiTarArchive.RegularFileMode)
            throw new ContainerRuntimeException($"'{source}' was copied to '{destination}', but its permissions could not be set: Apple's container runtime does not copy them, and the 'chmod' command that sets them in the container exited with code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}. {result.StandardError.Trim()}".TrimEnd(), this, statusCode: null);
    }

    /// <inheritdoc cref="CopyToContainerAsync"/>
    internal override async Task CopyFromContainerAsync(string id, string source, string destination, CancellationToken cancellationToken)
    {
        var target = Directory.Exists(destination) ? Path.Combine(destination, source[(source.LastIndexOf('/', StringComparison.Ordinal) + 1)..]) : destination;
        await base.CopyFromContainerAsync(id, source, destination, cancellationToken).ConfigureAwait(false);

        // A link is not followed: it can point to any file of the host
        if (OperatingSystem.IsWindows() || new FileInfo(target) is not { Exists: true, LinkTarget: null })
            return;

        var mode = await ContainerFileCommands.GetFileModeAsync(this, id, source, cancellationToken).ConfigureAwait(false);
        File.SetUnixFileMode(target, mode & DockerApiTarArchive.PermissionsMask);
    }

    internal override ContainerInfo ParseInspect(string output)
    {
        var parsed = JsonSerializer.Deserialize(output, AppleInspectJsonContext.Default.AppleInspectResultArray);
        if (parsed is null || parsed.Length == 0)
            throw new InvalidOperationException("Unable to inspect the container: the runtime returned no data.");

        var result = parsed[0];
        var id = result.Id ?? result.Configuration?.Id ?? "";
        var address = GetAddress(result);
        var slash = address?.IndexOf('/', StringComparison.Ordinal) ?? -1;
        var status = GetStatus(result.Status);

        return new ContainerInfo
        {
            Id = id,
            Name = id,
            Image = GetImage(result.Configuration?.Image),
            State = ParseState(status),
            Status = status,
            IPAddress = slash >= 0 ? address![..slash] : address,
            Ports = GetPorts(result.Configuration?.PublishedPorts),
            Labels = result.Configuration?.Labels ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Environment = DockerContainerInfoParser.ParseEnvironment(result.Configuration?.InitProcess?.Environment),
        };
    }

    internal override IReadOnlyDictionary<int, int> ResolvePortMap(ContainerInfo info, ContainerDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(info);

        // The runtime reports the bindings it actually created, which is the only source that is correct for a
        // container adopted through ReuseId: its host ports were chosen by whichever run created it.
        if (info.Ports.Count > 0)
            return info.Ports;

        // Older CLI versions do not report 'publishedPorts', so fall back to what the container was created with.
        var map = new Dictionary<int, int>();
        foreach (var port in definition.Ports)
            map[port.Port] = GetHostPort(port, definition);

        return map;
    }

    private static Dictionary<int, int> GetPorts(List<ApplePublishedPortDto>? publishedPorts)
    {
        var ports = new Dictionary<int, int>();
        if (publishedPorts is null)
            return ports;

        foreach (var port in publishedPorts)
        {
            if (port.Proto is null or "tcp" or "udp" && port.HostPort > 0)
                ports[port.ContainerPort] = port.HostPort;
        }

        return ports;
    }

    private static ContainerState ParseState(string? status)
    {
        return status switch
        {
            "created" => ContainerState.Created,
            "running" => ContainerState.Running,
            "stopped" or "exited" => ContainerState.Exited,
            _ => ContainerState.Unknown,
        };
    }

    private static string? GetStatus(JsonElement status)
    {
        if (status.ValueKind is JsonValueKind.String)
            return status.GetString();

        if (status.ValueKind is JsonValueKind.Object &&
            status.TryGetProperty("state", out var stateElement) &&
            stateElement.ValueKind is JsonValueKind.String)
        {
            return stateElement.GetString();
        }

        return null;
    }

    private static string? GetAddress(AppleInspectResult result)
    {
        var status = result.Status;
        if (status.ValueKind is JsonValueKind.Object &&
            status.TryGetProperty("networks", out var networksElement) &&
            networksElement.ValueKind is JsonValueKind.Array)
        {
            foreach (var network in networksElement.EnumerateArray())
            {
                if (network.ValueKind is not JsonValueKind.Object)
                    continue;

                if (network.TryGetProperty("ipv4Address", out var ipv4Element) && ipv4Element.ValueKind is JsonValueKind.String)
                    return ipv4Element.GetString();

                if (network.TryGetProperty("address", out var addressElement) && addressElement.ValueKind is JsonValueKind.String)
                    return addressElement.GetString();
            }
        }

        if (result.Networks is { Count: > 0 })
            return result.Networks[0].Ipv4Address ?? result.Networks[0].Address;

        return null;
    }

    private static string? GetImage(JsonElement? image)
    {
        if (image is null)
            return null;

        var value = image.Value;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Object when value.TryGetProperty("reference", out var referenceElement) && referenceElement.ValueKind is JsonValueKind.String => referenceElement.GetString(),
            _ => null,
        };
    }

    private static void AddOption(List<string> args, string flag, string? value)
    {
        if (value is not null)
        {
            args.Add(flag);
            args.Add(value);
        }
    }

    private static void AppendMount(List<string> args, IMount mount)
    {
        switch (mount)
        {
            case BindMount bind:
                AddMountDescriptor(args, "bind", bind.Source, bind.Target, bind.ReadOnly);
                break;

            case VolumeMount volume:
                AddMountDescriptor(args, "volume", volume.Name, volume.Target, volume.ReadOnly);
                break;

            case OwnedVolumeMount owned:
                AddMountDescriptor(args, "volume", owned.Volume.Name, owned.Target, owned.ReadOnly);
                break;

            case TmpfsMount tmpfs:
                if (tmpfs.Size is not null || tmpfs.Mode is not null)
                    throw new NotSupportedException("Apple's container runtime does not take options for a tmpfs mount.");

                args.Add("--tmpfs");
                args.Add(tmpfs.Target);
                break;

            default:
                throw new NotSupportedException($"Mount type '{mount.GetType()}' is not supported.");
        }
    }

    private static void AddMountDescriptor(List<string> args, string type, string source, string target, bool readOnly)
    {
        // Apple's parser splits the descriptor on ',' without honouring quotes, so a value containing one cannot be
        // expressed at all.
        EnsureDescriptorValue(source);
        EnsureDescriptorValue(target);

        args.Add("--mount");
        args.Add(readOnly
            ? $"type={type},source={source},target={target},readonly"
            : $"type={type},source={source},target={target}");
    }

    private static void EnsureDescriptorValue(string value)
    {
        if (value.Contains(',', StringComparison.Ordinal))
            throw new NotSupportedException($"Apple's container runtime cannot use '{value}' because it contains a comma.");
    }
}
