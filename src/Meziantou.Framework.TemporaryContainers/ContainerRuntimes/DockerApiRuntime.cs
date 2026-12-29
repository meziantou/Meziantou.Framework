using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Meziantou.Framework;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.TemporaryContainers.Internals;

internal sealed partial class DockerApiRuntime : ContainerRuntime
{
    private static readonly char[] ContainerPathSeparators = ['/', '\\'];

    // A daemon that is reachable answers '/version' at once. The timeout only matters when the socket exists and the
    // daemon behind it never answers, and it has to leave room for a thread pool that is busy starting many tests.
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    private readonly Func<DockerEndpointDiscovery> _createDiscovery;
    private readonly DockerRegistryAuthProvider _authProvider;
    private readonly Lock _connectionLock = new();
    private volatile DockerApiConnection? _connection;
    private Task<DockerApiConnection?>? _connectionProbe;
    private volatile string? _unavailableReason;

    internal DockerApiRuntime()
        : this(DockerEndpointDiscovery.CreateForCurrentProcess, new DockerRegistryAuthProvider())
    {
    }

    internal DockerApiRuntime(Func<DockerEndpointDiscovery> createDiscovery, DockerRegistryAuthProvider authProvider)
        : base("DockerApi")
    {
        _createDiscovery = createDiscovery;
        _authProvider = authProvider;
    }

    public override async Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default)
        => await EnsureConnectionAsync(cancellationToken).ConfigureAwait(false) is not null;

    internal override bool SupportsReaper => true;

    internal override bool SupportsImageCleanup => true;

    internal override bool LogsIncludeTimestamps => true;

    internal override bool LogTimesMatchContainerTimes => true;

    internal override async Task<string> EnsureCreatedAsync(ContainerDefinition definition, CancellationToken cancellationToken)
    {
        if (definition.ReuseId is { } reuseId && await FindReusableContainerAsync(reuseId, cancellationToken).ConfigureAwait(false) is { } reusedContainerId)
            return reusedContainerId;

        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        if (definition.Logging.Logger is { } logger)
            Log.DockerApiEndpointSelected(logger, connection.Endpoint.DisplayName, connection.Endpoint.Source);

        var imageRef = await PrepareImageAsync(definition, cancellationToken).ConfigureAwait(false);
        var payload = DockerApiCreateRequestBuilder.Build(definition, imageRef, hostIpSupported: !connection.IsWindowsDaemon, GetProxyVariables(connection, definition.Logging.Logger));
        var body = DockerApiCreateRequestBuilder.Serialize(definition, payload);
        var endpoint = "/containers/create";

        // A reused container gets a deterministic name so the daemon itself rejects a second creation: two processes
        // that start at the same time would otherwise both find nothing and both create one.
        var name = definition.Name is { Length: > 0 } definitionName
            ? definitionName
            : definition.ReuseId is { } namedReuseId ? ResourceNaming.GetReuseName(namedReuseId) : null;

        var query = new List<string>();
        if (name is not null)
            query.Add("name=" + Uri.EscapeDataString(name));

        if (definition.Platform is { } platform)
            query.Add("platform=" + Uri.EscapeDataString(platform));

        if (query.Count > 0)
            endpoint += "?" + string.Join('&', query);

        definition.Creation?.IsRequested = true;
        var id = await PendingCreation.RunAsync(ct => SendCreateRequestAsync(endpoint, body, isConflictAllowed: definition.ReuseId is not null, ct), cancellationToken).ConfigureAwait(false);
        if (id is null)
        {
            // Another process created the container between the lookup and the creation. Adopting it is the whole
            // point of a reuse identifier.
            return await ReuseAdoption.FindAsync(ct => FindReusableContainerAsync(definition.ReuseId!, ct), cancellationToken).ConfigureAwait(false)
                ?? throw CreateException($"Unable to create the container: the name '{name}' is already used by a container that does not belong to this library.", HttpStatusCode.Conflict);
        }

        await ConnectAdditionalNetworksAsync(id, definition, cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>Creates a container and returns its id, or <see langword="null"/> when its name is taken and <paramref name="isConflictAllowed"/> is set.</summary>
    private async Task<string?> SendCreateRequestAsync(string endpoint, string body, bool isConflictAllowed, CancellationToken cancellationToken)
    {
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await SendAsync(HttpMethod.Post, endpoint, content, cancellationToken, allowedStatusCodes: isConflictAllowed ? [HttpStatusCode.Conflict] : null).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Conflict)
            return null;

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var createResponse = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.CreateContainerResponse, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(createResponse?.Id))
            throw CreateException("Unable to create the container: the Docker API response does not contain an id.", statusCode: null);

        return createResponse.Id;
    }

    /// <summary>Connects a new container to the networks it was not created on. The daemons older than API 1.44 only take one network at creation.</summary>
    private async Task ConnectAdditionalNetworksAsync(string id, ContainerDefinition definition, CancellationToken cancellationToken)
    {
        var (_, additionalNetworks) = definition.Network.GetNetworkPlan();
        if (additionalNetworks.Count == 0)
            return;

        try
        {
            foreach (var attachment in additionalNetworks)
                await ConnectNetworkAsync(id, attachment, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The caller never learns the id of a container whose creation failed, so nobody else would remove it.
            await DeleteQuietlyAsync(id, PendingCreation.GetCleanupTimeout(cancellationToken)).ConfigureAwait(false);
            throw;
        }
    }

    private async Task ConnectNetworkAsync(string id, ContainerNetworkAttachment attachment, CancellationToken cancellationToken)
    {
        var request = new DockerApiModels.NetworkConnectRequest
        {
            Container = id,
            EndpointConfig = new DockerApiModels.EndpointSettings { Aliases = attachment.Aliases.Count > 0 ? [.. attachment.Aliases] : null },
        };

        using var content = CreateJsonContent(request, DockerApiJsonContext.Default.NetworkConnectRequest);
        using var response = await SendAsync(HttpMethod.Post, "/networks/" + Uri.EscapeDataString(attachment.Network) + "/connect", content, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteQuietlyAsync(string id, TimeSpan timeout)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            await DeleteAsync(id, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // The creation failure is what the caller needs to see.
        }
    }

    internal override async Task StartAsync(string id, CancellationToken cancellationToken)
    {
        // An adopted container is already running, and the daemon reports that with '304 Not Modified' instead of a success status.
        using var response = await SendAsync(HttpMethod.Post, "/containers/" + Uri.EscapeDataString(id) + "/start", content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotModified]).ConfigureAwait(false);
    }

    internal override async Task StopAsync(string id, CancellationToken cancellationToken)
    {
        // Same as StartAsync: a container that already exited is reported with '304 Not Modified'.
        using var response = await SendAsync(HttpMethod.Post, "/containers/" + Uri.EscapeDataString(id) + "/stop", content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotModified]).ConfigureAwait(false);
    }

    internal override async Task RestartAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/containers/" + Uri.EscapeDataString(id) + "/restart", content: null, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task PauseAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/containers/" + Uri.EscapeDataString(id) + "/pause", content: null, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task UnpauseAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/containers/" + Uri.EscapeDataString(id) + "/unpause", content: null, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task KillAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "/containers/" + Uri.EscapeDataString(id) + "/kill", content: null, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        // 'v=1' removes the anonymous volumes the image declared, which would otherwise pile up after every run. Named
        // volumes are never touched by it.
        var endpoint = "/containers/" + Uri.EscapeDataString(id) + "?force=1&v=1";
        using var response = await SendAsync(HttpMethod.Delete, endpoint, content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound, HttpStatusCode.Conflict]).ConfigureAwait(false);
        if (response.StatusCode is not HttpStatusCode.Conflict)
            return;

        // The daemon is already removing the container, for instance because it is removed when it exits. The caller
        // expects it to be gone.
        for (var i = 0; i < 50; i++)
        {
            if (!await ExistsAsync(id, cancellationToken).ConfigureAwait(false))
                return;

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
        }

        using var _ = await SendAsync(HttpMethod.Delete, endpoint, content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound]).ConfigureAwait(false);
    }

    internal override async Task<bool> ExistsAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "/containers/" + Uri.EscapeDataString(id) + "/json", content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound]).ConfigureAwait(false);
        return response.StatusCode != HttpStatusCode.NotFound;
    }

    internal override async Task CreateVolumeAsync(VolumeDefinition definition, string name, string instanceId, CancellationToken cancellationToken)
    {
        var labels = ResourceLabels.Build(definition.Labels, definition.ReuseId, sessionOwned: true, definition.Identity);
        labels[ResourceLabels.Instance] = instanceId;

        var payload = new DockerApiModels.VolumeCreateRequest
        {
            Name = name,
            Driver = definition.Driver,
            DriverOpts = definition.DriverOptions.Count > 0 ? definition.DriverOptions.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal) : null,
            Labels = labels,
        };

        using var content = CreateJsonContent(payload, DockerApiJsonContext.Default.VolumeCreateRequest);
        using var response = await SendAsync(HttpMethod.Post, "/volumes/create", content, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task DeleteVolumeAsync(string name, CancellationToken cancellationToken)
    {
        // A volume still used by a container answers 409, which the caller detects by probing the volume again rather
        // than by an exception, so removal behaves like the CLI runtimes.
        using var response = await SendAsync(HttpMethod.Delete, "/volumes/" + Uri.EscapeDataString(name) + "?force=1", content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound, HttpStatusCode.Conflict]).ConfigureAwait(false);
    }

    internal override async Task<bool> VolumeExistsAsync(string name, CancellationToken cancellationToken)
        => await GetVolumeLabelsAsync(name, cancellationToken).ConfigureAwait(false) is not null;

    internal override async Task<IReadOnlyDictionary<string, string>?> GetVolumeLabelsAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "/volumes/" + Uri.EscapeDataString(name), content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound]).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var volume = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.VolumeInspectResponse, cancellationToken).ConfigureAwait(false);
        return volume?.Labels ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal override bool SupportsNetworks => true;

    internal override async Task CreateNetworkAsync(NetworkDefinition definition, string name, string instanceId, CancellationToken cancellationToken)
    {
        var labels = ResourceLabels.Build(definition.Labels, definition.ReuseId, sessionOwned: true, definition.Identity);
        labels[ResourceLabels.Instance] = instanceId;

        var payload = new DockerApiModels.NetworkCreateRequest
        {
            Name = name,
            Driver = definition.Driver,
            Internal = definition.Internal,

            // The daemon accepts two networks with the same name otherwise, up to API 1.43.
            CheckDuplicate = true,
            Labels = labels,
        };

        using var content = CreateJsonContent(payload, DockerApiJsonContext.Default.NetworkCreateRequest);
        using var response = await SendAsync(HttpMethod.Post, "/networks/create", content, cancellationToken).ConfigureAwait(false);
    }

    internal override async Task DeleteNetworkAsync(string name, CancellationToken cancellationToken)
    {
        // A network a container still joins answers 403 (409 on older daemons), which the caller detects by probing the
        // network again, like a volume.
        using var response = await SendAsync(HttpMethod.Delete, "/networks/" + Uri.EscapeDataString(name), content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound, HttpStatusCode.Forbidden, HttpStatusCode.Conflict]).ConfigureAwait(false);
    }

    internal override async Task<IReadOnlyDictionary<string, string>?> GetNetworkLabelsAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "/networks/" + Uri.EscapeDataString(name), content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound]).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var network = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.NetworkSummary, cancellationToken).ConfigureAwait(false);
        return network?.Labels ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedNetworksAsync(CancellationToken cancellationToken)
    {
        var endpoint = "/networks?filters=" + Uri.EscapeDataString(BuildManagedLabelFilter());
        using var response = await SendAsync(HttpMethod.Get, endpoint, content: null, cancellationToken).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var networks = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.NetworkSummaryArray, cancellationToken).ConfigureAwait(false);
        if (networks is null)
            return [];

        // A network is removed by name, which is also how the library refers to it everywhere else.
        var resources = new List<ManagedResource>(networks.Length);
        foreach (var network in networks)
        {
            if (!string.IsNullOrEmpty(network.Name))
                resources.Add(new ManagedResource(network.Name, network.Labels ?? new Dictionary<string, string>(StringComparer.Ordinal)));
        }

        return resources;
    }

    internal override async Task DeleteImageAsync(string image, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, "/images/" + Uri.EscapeDataString(image), content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound]).ConfigureAwait(false);
    }

    internal override async Task<ContainerInfo> InspectAsync(string id, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "/containers/" + Uri.EscapeDataString(id) + "/json", content: null, cancellationToken).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var result = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.DockerInspectResult, cancellationToken).ConfigureAwait(false)
            ?? throw CreateException("Unable to inspect the container: the Docker API response is empty.", statusCode: null);

        return DockerContainerInfoParser.ParseInspectResult(result);
    }

    internal override async IAsyncEnumerable<LogEntry> GetLogsAsync(string id, ContainerLogsOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var endpoint = BuildLogsEndpoint(id, options);
        using var response = await SendAsync(HttpMethod.Get, endpoint, content: null, cancellationToken, completionOption: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var entries = await HasTerminalAsync(id, response, cancellationToken).ConfigureAwait(false) ? ReadRawLogsAsync(stream, cancellationToken) : ReadMultiplexedLogsAsync(stream, cancellationToken);
        await foreach (var entry in entries.ConfigureAwait(false))
            yield return entry;
    }

    /// <summary>Determines whether the logs come from a terminal, in which case the daemon sends them as they are, without the frames that separate the standard output from the standard error.</summary>
    private async Task<bool> HasTerminalAsync(string id, HttpResponseMessage logs, CancellationToken cancellationToken)
    {
        // The daemons older than API 1.42 give the same type to both formats
        if (logs.Content.Headers.ContentType?.MediaType is "application/vnd.docker.multiplexed-stream")
            return false;

        try
        {
            var info = await InspectAsync(id, cancellationToken).ConfigureAwait(false);
            return info.HasTerminal;
        }
        catch (ContainerRuntimeException ex) when (ex.StatusCode is HttpStatusCode.NotFound)
        {
            // The container was removed in the meantime
            return false;
        }
    }

    /// <summary>Reads the logs of a container that has a terminal. A terminal has a single output, reported as the standard output.</summary>
    internal static async IAsyncEnumerable<LogEntry> ReadRawLogsAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var buffer = new DockerStreamTextBuffer();
        var bytes = new byte[4096];
        int read;
        do
        {
            read = await stream.ReadAsync(bytes, cancellationToken).ConfigureAwait(false);
            buffer.Append(bytes.AsSpan(0, read), flush: read is 0);
            while (TryReadLogLine(buffer, LogStream.Stdout, out var entry, hasPartTimestamps: true))
            {
                if (entry is not null)
                    yield return entry;
            }
        }
        while (read > 0);

        if (TryReadTrailingLogLine(buffer, LogStream.Stdout, hasPartTimestamps: true) is { } trailing)
            yield return trailing;
    }

    internal static string BuildLogsEndpoint(string id, ContainerLogsOptions options)
    {
        var endpoint = new StringBuilder();
        endpoint.Append("/containers/").Append(Uri.EscapeDataString(id)).Append("/logs?timestamps=1");
        endpoint.Append("&stdout=").Append(options.IncludeStandardOutput ? '1' : '0');
        endpoint.Append("&stderr=").Append(options.IncludeStandardError ? '1' : '0');
        endpoint.Append("&follow=").Append(options.Follow ? '1' : '0');
        if (options.Since is { } since)
            endpoint.Append("&since=").Append(LogTimestamps.FormatUnix(since));

        if (options.Until is { } until)
            endpoint.Append("&until=").Append(LogTimestamps.FormatUnix(until));

        if (options.Tail is { } tail)
            endpoint.Append("&tail=").Append(tail.ToString(CultureInfo.InvariantCulture));

        return endpoint.ToString();
    }

    internal override async Task<ExecResult> ExecAsync(string id, ExecOptions options, CancellationToken cancellationToken)
    {
        var createExecRequest = new DockerApiModels.ExecCreateRequest
        {
            AttachStdout = !options.Detach,
            AttachStderr = !options.Detach,
            AttachStdin = options.StandardInput is not null,
            Tty = options.Tty,
            Privileged = options.Privileged,
            Cmd = [.. options.Command],
            Env = [.. options.Environment.Select(static pair => pair.Key + "=" + pair.Value)],
            User = options.User,
            WorkingDir = options.WorkingDirectory,
        };

        using var createExecContent = CreateJsonContent(createExecRequest, DockerApiJsonContext.Default.ExecCreateRequest);
        using var createExecResponse = await SendAsync(HttpMethod.Post, "/containers/" + Uri.EscapeDataString(id) + "/exec", createExecContent, cancellationToken).ConfigureAwait(false);
        using var createExecStream = await createExecResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var createExecResult = await JsonSerializer.DeserializeAsync(createExecStream, DockerApiJsonContext.Default.ExecCreateResponse, cancellationToken).ConfigureAwait(false);
        var execId = createExecResult?.Id ?? throw CreateException("Unable to create exec command: missing exec id.", statusCode: null);

        var startExecRequest = JsonSerializer.Serialize(new DockerApiModels.ExecStartRequest { Detach = options.Detach, Tty = options.Tty }, DockerApiJsonContext.Default.ExecStartRequest);
        var startEndpoint = "/exec/" + Uri.EscapeDataString(execId) + "/start";

        if (options.Detach)
        {
            using var detachedContent = new StringContent(startExecRequest, Encoding.UTF8, "application/json");
            using var detachedResponse = await SendAsync(HttpMethod.Post, startEndpoint, detachedContent, cancellationToken).ConfigureAwait(false);
            return new ExecResult(0, "", "");
        }

        string standardOutput;
        string standardError;
        if (options.StandardInput is { } standardInput)
        {
            (standardOutput, standardError) = await StartExecWithStandardInputAsync(startEndpoint, startExecRequest, standardInput, options, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            using var startExecContent = new StringContent(startExecRequest, Encoding.UTF8, "application/json");
            using var startExecResponse = await SendAsync(HttpMethod.Post, startEndpoint, startExecContent, cancellationToken, completionOption: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            await using var startExecStream = await startExecResponse.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            (standardOutput, standardError) = await ReadExecOutputAsync(startExecStream, options, cancellationToken).ConfigureAwait(false);
        }

        var exitCode = await WaitForExecExitCodeAsync(execId, cancellationToken).ConfigureAwait(false);
        return new ExecResult(exitCode, standardOutput, standardError);
    }

    /// <summary>Starts an exec over a connection the daemon takes over, sends the standard input while the output is read, and closes the input side once it is sent, which is how the process sees the end of its input.</summary>
    private async Task<(string StandardOutput, string StandardError)> StartExecWithStandardInputAsync(string endpoint, string body, InputSource standardInput, ExecOptions options, CancellationToken cancellationToken)
    {
        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        var (upgraded, statusCode, errorBody) = await DockerApiTransport.SendUpgradeRequestAsync(connection.Endpoint, connection.Tls, BuildEndpoint(connection, endpoint), body, cancellationToken).ConfigureAwait(false);
        if (upgraded is null)
            throw CreateException("Docker API request POST " + endpoint + " failed with status " + (int)statusCode + " (" + statusCode.ToString() + "): " + errorBody, statusCode);

        await using (upgraded.ConfigureAwait(false))
        {
            using var inputCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var outputCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            // The output is read while the input is written: a process that echoes its input would otherwise fill the
            // buffers of the connection and never read the rest.
            var output = ReadExecOutputAsync(upgraded.Stream, options, outputCancellation.Token);
            var input = WriteStandardInputAsync(upgraded, standardInput, options.Tty, inputCancellation.Token);
            await Task.WhenAny(input, output).ConfigureAwait(false);
            if (input.IsFaulted && !output.IsCompleted)
            {
                // The process waits for an input that does not come
                await outputCancellation.CancelAsync().ConfigureAwait(false);
                await WaitForAbandonedTaskAsync(output).ConfigureAwait(false);
                await input.ConfigureAwait(false);
            }

            // The output ends with the process, which does not have to read its whole input. The source can still be
            // waiting for data that nobody needs any more.
            try
            {
                return await output.ConfigureAwait(false);
            }
            finally
            {
                await inputCancellation.CancelAsync().ConfigureAwait(false);
                await WaitForAbandonedTaskAsync(input).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Waits for a canceled task whose result does not matter. A source or a target can ignore its cancellation, so the wait is limited.</summary>
    private static async Task WaitForAbandonedTaskAsync(Task task)
    {
        _ = task.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None)).ConfigureAwait(false);
    }

    /// <summary>Copies the standard input to the exec. The source is read asynchronously, so a slow source does not hold a thread of the pool while it is pumped.</summary>
    private static async Task WriteStandardInputAsync(DockerApiTransport.UpgradedConnection connection, InputSource standardInput, bool tty, CancellationToken cancellationToken)
    {
        var isLineStart = true;
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            while (true)
            {
                var read = await standardInput.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                    break;

                if (!await TrySendAsync(async () => await connection.Stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false)).ConfigureAwait(false))
                    return;

                isLineStart = buffer[read - 1] is (byte)'\n' or (byte)'\r';
            }

            await TrySendAsync(async () =>
            {
                // Closing the input would close the terminal, and the output that was not read yet with it. The end of the
                // input of a terminal is a character (Ctrl+D), which only means that at the start of a line: elsewhere, the
                // first one sends the unfinished line to the process.
                if (tty)
                    await connection.Stream.WriteAsync(isLineStart ? "\u0004"u8.ToArray() : "\u0004\u0004"u8.ToArray(), cancellationToken).ConfigureAwait(false);

                await connection.Stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (!tty)
                    await connection.CloseWriteAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        // A process that exits without reading its whole input closes the connection under the writer. What it printed and its
        // exit code are still what the caller asked for. A failure of the source is not ignored: the process waits for the rest.
        static async Task<bool> TrySendAsync(Func<Task> send)
        {
            try
            {
                await send().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                return false;
            }
        }
    }

    /// <summary>Reads the output of an exec: multiplexed frames, or the raw bytes of the terminal when the exec has one. The output goes to the streams of the options when they are set, and is decoded as text otherwise.</summary>
    internal static async Task<(string StandardOutput, string StandardError)> ReadExecOutputAsync(Stream stream, ExecOptions options, CancellationToken cancellationToken)
    {
        if (options.Tty)
        {
            // A terminal has a single output, which carries both streams.
            if (options.StandardOutput is { } target)
            {
                await stream.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                return ("", "");
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            return (await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false), "");
        }

        if (options.StandardOutput is null && options.StandardError is null)
            return await ReadMultiplexedTextAsync(stream, cancellationToken).ConfigureAwait(false);

        // At least one stream has a target: the other one is decoded as text.
        using var frames = new DockerMultiplexedStreamReader(stream);
        using var standardOutputText = new DockerStreamTextBuffer();
        using var standardErrorText = new DockerStreamTextBuffer();
        var standardOutput = new StringBuilder();
        var standardError = new StringBuilder();
        while (await frames.ReadFrameAsync(cancellationToken).ConfigureAwait(false))
        {
            var isStandardError = frames.CurrentStream is LogStream.Stderr;
            if ((isStandardError ? options.StandardError : options.StandardOutput) is { } target)
            {
                await target.WriteAsync(frames.CurrentPayloadMemory, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                AppendText(isStandardError ? standardErrorText : standardOutputText, isStandardError ? standardError : standardOutput, frames.CurrentPayload, flush: false);
            }
        }

        AppendText(standardOutputText, standardOutput, [], flush: true);
        AppendText(standardErrorText, standardError, [], flush: true);
        return (standardOutput.ToString(), standardError.ToString());

        static void AppendText(DockerStreamTextBuffer buffer, StringBuilder builder, ReadOnlySpan<byte> bytes, bool flush)
        {
            buffer.Append(bytes, flush);
            builder.Append(buffer.Pending);
            buffer.Clear();
        }
    }

    /// <summary>Reads the exit code of an exec. The output stream ends when the process closes it, which is not necessarily when the process exits, and the daemon records the exit asynchronously, so the exec is polled until the daemon reports it as done.</summary>
    private async Task<int> WaitForExecExitCodeAsync(string execId, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromMilliseconds(10);
        while (true)
        {
            using (var response = await SendAsync(HttpMethod.Get, "/exec/" + Uri.EscapeDataString(execId) + "/json", content: null, cancellationToken).ConfigureAwait(false))
            {
                using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var result = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.ExecInspectResponse, cancellationToken).ConfigureAwait(false)
                    ?? throw CreateException("Unable to inspect exec command result.", statusCode: null);

                if (!result.Running && result.ExitCode is { } exitCode)
                    return unchecked((int)exitCode);
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 500));
        }
    }

    internal override async Task<Stream> OpenReadAsync(string id, string path, CancellationToken cancellationToken)
    {
        var (resolvedPath, _) = await ResolvePathAsync(id, path, cancellationToken).ConfigureAwait(false);
        try
        {
            var (content, _, _) = await OpenArchiveFileAsync(id, resolvedPath, path, cancellationToken).ConfigureAwait(false);
            return content;
        }
        catch (ContainerRuntimeException ex) when (ex.StatusCode is HttpStatusCode.NotFound)
        {
            // The daemon does not see the mounts of the running container, such as /proc, while its processes do
            try
            {
                return await ContainerFileCommands.OpenReadAsync(this, id, path, cancellationToken).ConfigureAwait(false);
            }
            catch (ContainerRuntimeException)
            {
            }

            throw;
        }
    }

    /// <summary>Opens the file the archive endpoint returns for a path. The returned stream reads the file from the response as it is read, and owns the response.</summary>
    private async Task<(Stream Content, UnixFileMode Mode, DateTimeOffset ModificationTime)> OpenArchiveFileAsync(string id, string resolvedPath, string requestedPath, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, BuildArchiveEndpoint(id, resolvedPath), content: null, cancellationToken, completionOption: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        try
        {
            var archive = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await DockerApiTarArchive.OpenSingleFileAsync(archive, requestedPath, response, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    internal override async Task WriteFileAsync(string id, string path, Stream content, CancellationToken cancellationToken)
    {
        // A stream whose length is unknown is copied to a temporary file first; any other one is sent as it is read.
        var seekableContent = await DockerApiTarArchive.EnsureSeekableAsync(content, cancellationToken).ConfigureAwait(false);
        try
        {
            var (resolvedPath, stat) = await ResolveDestinationAsync(id, path, isDirectory: false, cancellationToken).ConfigureAwait(false);
            if (stat is { IsDirectory: true })
                throw CreateException($"Unable to write the file '{path}' to the container: the path is a directory.", statusCode: null);

            var entryName = GetContainerPathName(resolvedPath);
            await PutArchiveAsync(id, GetContainerParentPath(resolvedPath), (destination, ct) => DockerApiTarArchive.WriteFileAsync(destination, entryName, seekableContent, DockerApiTarArchive.RegularFileMode, ct), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!ReferenceEquals(seekableContent, content))
                await seekableContent.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal override async Task CopyToContainerAsync(string id, string source, string destination, CancellationToken cancellationToken)
    {
        // 'docker cp' copies into an existing directory under the name of the source, and renames the source to the destination otherwise.
        var sourceIsDirectory = Directory.Exists(source);
        var (resolvedDestination, stat) = await ResolveDestinationAsync(id, destination, sourceIsDirectory, cancellationToken).ConfigureAwait(false);
        var destinationIsDirectory = stat is { IsDirectory: true };
        var targetDirectory = destinationIsDirectory ? resolvedDestination : GetContainerParentPath(resolvedDestination);
        var entryName = GetContainerPathName(destinationIsDirectory ? source : resolvedDestination);

        if (sourceIsDirectory)
        {
            if (stat is { IsDirectory: false })
                throw CreateException($"Unable to copy the directory '{source}' to the container: '{destination}' is a file.", statusCode: null);

            await PutArchiveAsync(id, targetDirectory, (stream, ct) => DockerApiTarArchive.WriteDirectoryAsync(stream, source, entryName + "/", additionalFile: null, ignore: null, onSocketSkipped: null, ct), cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var file = File.OpenRead(source);
        var mode = DockerApiTarArchive.GetFileMode(source);
        await PutArchiveAsync(id, targetDirectory, (stream, ct) => DockerApiTarArchive.WriteFileAsync(stream, entryName, file, mode, ct), cancellationToken).ConfigureAwait(false);
    }

    internal override async Task CopyFromContainerAsync(string id, string source, string destination, CancellationToken cancellationToken)
    {
        var (resolvedSource, sourceStat) = await ResolvePathAsync(id, source, cancellationToken).ConfigureAwait(false);
        if (sourceStat is { IsDirectory: true })
        {
            using var response = await SendAsync(HttpMethod.Get, BuildArchiveEndpoint(id, resolvedSource), content: null, cancellationToken, completionOption: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            await using var archive = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            // A destination directory that does not exist yet takes the place of the copied one, so the archive's own top-level directory is dropped.
            var destinationExists = Directory.Exists(destination);
            Directory.CreateDirectory(destination);
            await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination, stripFirstSegment: !destinationExists, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Same as CopyToContainerAsync, the other way around: an existing directory receives the file under its own name.
        var targetFile = Directory.Exists(destination) ? Path.Combine(destination, GetContainerPathName(source)) : destination;
        if (Path.GetDirectoryName(Path.GetFullPath(targetFile)) is { } parent)
            Directory.CreateDirectory(parent);

        var (content, mode, modificationTime) = await OpenArchiveFileAsync(id, resolvedSource, source, cancellationToken).ConfigureAwait(false);
        await using (content.ConfigureAwait(false))
            await DockerApiTarArchive.WriteHostFileAsync(targetFile, content, mode, modificationTime, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolves the path a file or a directory is written to. The daemon replaces a last segment that is a link instead of following it.</summary>
    private async Task<(string Path, DockerApiModels.ContainerPathStat? Stat)> ResolveDestinationAsync(string id, string path, bool isDirectory, CancellationToken cancellationToken)
    {
        var (resolvedPath, stat) = await ResolvePathAsync(id, path, cancellationToken).ConfigureAwait(false);

        // Without this, the separator would be lost, and a file would be created under the name of the directory. A directory
        // that is copied creates it.
        if (!isDirectory && stat is not { IsDirectory: true } && path.Length > 0 && ContainerPathSeparators.Contains(path[^1]))
            throw CreateException($"Unable to copy to '{path}': the container does not have this directory.", HttpStatusCode.NotFound);

        return (resolvedPath, stat);
    }

    /// <summary>Replaces a path that is a symbolic link with the path it points to.</summary>
    /// <remarks>The archive endpoint resolves every link of a path but the last one, and archives a last one that is a link as a link, without content. Reading the path through the container (<c>cat</c>) follows the link, so the path is resolved first to behave the same. The daemon reports the target of a link fully resolved, relative to the root of the container.</remarks>
    private async Task<(string Path, DockerApiModels.ContainerPathStat? Stat)> ResolvePathAsync(string id, string path, CancellationToken cancellationToken)
    {
        var stat = await StatPathAsync(id, path, cancellationToken).ConfigureAwait(false);
        if (stat is { IsSymbolicLink: true, LinkTarget: { Length: > 0 } linkTarget })
            return (linkTarget, await StatPathAsync(id, linkTarget, cancellationToken).ConfigureAwait(false));

        return (path, stat);
    }

    /// <summary>Extracts an archive in a directory of the container. The archive is written into the body of the request as it is sent.</summary>
    private async Task PutArchiveAsync(string id, string directory, Func<Stream, CancellationToken, Task> writeArchive, CancellationToken cancellationToken)
    {
        var endpoint = BuildArchiveEndpoint(id, directory);
        try
        {
            using var content = DockerApiTarArchive.CreateContent(writeArchive);
            using var response = await SendAsync(HttpMethod.Put, endpoint, content, cancellationToken).ConfigureAwait(false);
        }
        catch (ContainerRuntimeException ex) when (ex.InnerException is HttpRequestException or IOException)
        {
            // The daemon refuses an archive, such as for a directory that does not exist, before it reads it. It then closes
            // the connection while a large archive is still being sent, and its answer is lost. An empty archive gets the
            // same answer, and changes nothing if it is accepted.
            using var emptyContent = DockerApiTarArchive.CreateContent(static async (stream, ct) => await stream.WriteAsync(new byte[1024], ct).ConfigureAwait(false));
            using var response = await SendAsync(HttpMethod.Put, endpoint, emptyContent, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Reads the metadata the daemon reports for a container path. Returns <see langword="null"/> when the path does not exist.</summary>
    private async Task<DockerApiModels.ContainerPathStat?> StatPathAsync(string id, string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Head, BuildArchiveEndpoint(id, path), content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound]).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        if (!response.Headers.TryGetValues("X-Docker-Container-Path-Stat", out var values) || values.FirstOrDefault() is not { Length: > 0 } encoded)
            return null;

        var buffer = new byte[encoded.Length];
        if (!Convert.TryFromBase64String(encoded, buffer, out var written))
            return null;

        return JsonSerializer.Deserialize(buffer.AsSpan(0, written), DockerApiJsonContext.Default.ContainerPathStat);
    }

    private static string BuildArchiveEndpoint(string id, string path)
        => "/containers/" + Uri.EscapeDataString(id) + "/archive?path=" + Uri.EscapeDataString(path);

    /// <summary>The last segment of a container path. <see cref="Path"/> cannot do it: it splits on the separators of the host, and the path of a Windows container reaches a Linux host unchanged.</summary>
    private static string GetContainerPathName(string path)
    {
        var trimmed = path.TrimEnd(ContainerPathSeparators);
        var separatorIndex = trimmed.LastIndexOfAny(ContainerPathSeparators);
        return separatorIndex < 0 ? trimmed : trimmed[(separatorIndex + 1)..];
    }

    /// <summary>The directory a container path lives in. See <see cref="GetContainerPathName"/> for why <see cref="Path"/> is not used.</summary>
    private static string GetContainerParentPath(string path)
    {
        var trimmed = path.TrimEnd(ContainerPathSeparators);
        return trimmed.LastIndexOfAny(ContainerPathSeparators) switch
        {
            < 0 => ".",
            0 => "/",
            var separatorIndex => trimmed[..separatorIndex],
        };
    }

    internal override async Task<string?> GetRemoteDaemonHostAsync(CancellationToken cancellationToken)
    {
        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        return HostAddress.GetRemoteHost(connection.Endpoint);
    }

    internal override IReadOnlyDictionary<int, int> ResolvePortMap(ContainerInfo info, ContainerDefinition definition)
    {
        return info.Ports;
    }

    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedContainersAsync(CancellationToken cancellationToken)
        => await ListManagedResourcesAsync("/containers/json?all=1&filters=", cancellationToken).ConfigureAwait(false);

    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedImagesAsync(CancellationToken cancellationToken)
        => await ListManagedResourcesAsync("/images/json?filters=", cancellationToken).ConfigureAwait(false);

    private async Task<IReadOnlyList<ManagedResource>> ListManagedResourcesAsync(string endpointPrefix, CancellationToken cancellationToken)
    {
        var endpoint = endpointPrefix + Uri.EscapeDataString(BuildManagedLabelFilter());
        using var response = await SendAsync(HttpMethod.Get, endpoint, content: null, cancellationToken).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var items = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.ContainerSummaryArray, cancellationToken).ConfigureAwait(false);
        if (items is null)
            return [];

        var resources = new List<ManagedResource>(items.Length);
        foreach (var item in items)
        {
            if (!string.IsNullOrEmpty(item.Id))
                resources.Add(new ManagedResource(item.Id, item.Labels ?? new Dictionary<string, string>(StringComparer.Ordinal)));
        }

        return resources;
    }

    internal override async Task<IReadOnlyList<ManagedResource>> ListManagedVolumesAsync(CancellationToken cancellationToken)
    {
        var endpoint = "/volumes?filters=" + Uri.EscapeDataString(BuildManagedLabelFilter());
        using var response = await SendAsync(HttpMethod.Get, endpoint, content: null, cancellationToken).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var volumes = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.VolumeListResponse, cancellationToken).ConfigureAwait(false);
        if (volumes?.Volumes is null)
            return [];

        var resources = new List<ManagedResource>(volumes.Volumes.Count);
        foreach (var volume in volumes.Volumes)
        {
            if (!string.IsNullOrEmpty(volume.Name))
                resources.Add(new ManagedResource(volume.Name, volume.Labels ?? new Dictionary<string, string>(StringComparer.Ordinal)));
        }

        return resources;
    }

    private static string BuildManagedLabelFilter()
        => "{\"label\":[\"" + ResourceLabels.Managed + "\"]}";

    /// <summary>The path of the daemon socket, as the containers of the daemon see it.</summary>
    /// <remarks>On Linux, the daemon runs on the machine, so the socket this runtime connects to is the one to mount, rootless daemon included. On macOS and Windows, the daemon runs in a virtual machine: the socket this runtime connects to is a forwarding on the host, and the daemon's own socket is at the default path inside the machine.</remarks>
    internal override async Task<string> GetReaperSocketPathAsync(CancellationToken cancellationToken)
    {
        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsLinux() && connection.Endpoint.UnixSocketPath is { } socketPath)
            return socketPath.Value;

        return DefaultReaperSocketPath;
    }

    private async Task<string?> FindReusableContainerAsync(string reuseId, CancellationToken cancellationToken)
    {
        var labelFilter = JsonEncodedText.Encode(ResourceLabels.ReuseId + "=" + reuseId).ToString();
        var filters = "{\"label\":[\"" + labelFilter + "\"]}";

        var endpoint = "/containers/json?all=1&filters=" + Uri.EscapeDataString(filters);
        using var response = await SendAsync(HttpMethod.Get, endpoint, content: null, cancellationToken).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var containers = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.ContainerSummaryArray, cancellationToken).ConfigureAwait(false);
        if (containers is null)
            return null;

        foreach (var container in containers)
        {
            if (!string.IsNullOrWhiteSpace(container.Id))
                return container.Id;
        }

        return null;
    }

    /// <summary>Gets the proxies the docker configuration sets for the daemon. A configuration that cannot be read gives none, like in the docker CLI: nothing else needs it when the image is on the machine.</summary>
    private IReadOnlyList<KeyValuePair<string, string>> GetProxyVariables(DockerApiConnection connection, ILogger? logger)
    {
        try
        {
            return _authProvider.GetProxyVariables(connection.Endpoint.DockerHost);
        }
        catch (ContainerRuntimeException ex)
        {
            if (logger is not null)
                Log.ProxiesIgnored(logger, ex.Message);

            return [];
        }
    }

    private async Task<string> PrepareImageAsync(ContainerDefinition definition, CancellationToken cancellationToken)
    {
        var logger = definition.Logging.Logger;
        switch (definition.Image)
        {
            case RegistryImage registry:
                // The Engine API pulls every tag of a reference that has none, where the CLI pulls 'latest'.
                var imageName = ImageReference.WithDefaultTag(registry.Name);
                if (definition.PullPolicy is PullPolicy.Always || definition.PullPolicy is PullPolicy.IfMissing && !await ImageExistsAsync(imageName, definition.Platform, logger, cancellationToken).ConfigureAwait(false))
                    await PullImageAsync(imageName, definition.Platform, logger, cancellationToken).ConfigureAwait(false);

                return imageName;

            case ExistingImage existing:
                return existing.ImageId;

            case DockerfileImage dockerfile:
                return await BuildImageAsync(definition, dockerfile, cancellationToken).ConfigureAwait(false);

            case ArchiveImage archive:
                return await LoadImageAsync(archive, cancellationToken).ConfigureAwait(false);

            default:
                throw new NotSupportedException($"Image source '{definition.Image.GetType()}' is not supported.");
        }
    }

    private Task<bool> ImageExistsAsync(string imageName, string? platform, ILogger? logger, CancellationToken cancellationToken)
    {
        return RetryStrategy.ExecuteAsync(
            ct => ImageExistsCoreAsync(imageName, platform, ct),
            TransientError.IsTransient,
            Log.CreateImageLookupRetryCallback(logger, imageName),
            RetryStrategy.DefaultBaseDelay,
            cancellationToken);
    }

    private async Task<bool> ImageExistsCoreAsync(string imageName, string? platform, CancellationToken cancellationToken)
    {
        // A multi-platform image can be on the machine for another platform only. The daemon checks the platform since
        // API 1.49; an older one ignores the parameter, and the creation then reports the missing variant.
        var endpoint = "/images/" + Uri.EscapeDataString(imageName) + "/json";
        if (platform is not null)
            endpoint += "?platform=" + Uri.EscapeDataString(FormatPlatformAsJson(platform));

        using var response = await SendAsync(HttpMethod.Get, endpoint, content: null, cancellationToken, allowedStatusCodes: [HttpStatusCode.NotFound]).ConfigureAwait(false);
        return response.StatusCode != HttpStatusCode.NotFound;
    }

    /// <summary>Formats a platform such as <c>linux/arm64/v8</c> as the JSON object the image endpoints expect, where the other endpoints take the text as it is.</summary>
    internal static string FormatPlatformAsJson(string platform)
    {
        var parts = platform.Split('/');
        var json = new StringBuilder("{\"os\":\"").Append(JsonEncodedText.Encode(parts[0])).Append('"');
        if (parts.Length > 1)
            json.Append(",\"architecture\":\"").Append(JsonEncodedText.Encode(parts[1])).Append('"');

        if (parts.Length > 2)
            json.Append(",\"variant\":\"").Append(JsonEncodedText.Encode(parts[2])).Append('"');

        return json.Append('}').ToString();
    }

    /// <summary>Pulls the image, running the whole pull again when the registry fails for a reason that a second attempt can resolve.</summary>
    /// <remarks>A pull is idempotent, and the layers that were already fetched are cached by the daemon, so an attempt that follows a failure resumes instead of downloading everything again.</remarks>
    private Task PullImageAsync(string imageName, string? platform, ILogger? logger, CancellationToken cancellationToken)
    {
        return RetryStrategy.ExecuteAsync(
            ct => PullImageCoreAsync(imageName, platform, ct),
            TransientError.IsTransient,
            Log.CreateImagePullRetryCallback(logger, imageName),
            RetryStrategy.DefaultBaseDelay,
            cancellationToken);
    }

    private async Task PullImageCoreAsync(string imageName, string? platform, CancellationToken cancellationToken)
    {
        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        var endpoint = "/images/create?fromImage=" + Uri.EscapeDataString(imageName);
        if (platform is not null)
            endpoint += "&platform=" + Uri.EscapeDataString(platform);
        using var request = new HttpRequestMessage(HttpMethod.Post, BuildEndpoint(connection, endpoint));
        var registryAuth = await _authProvider.GetRegistryAuthHeaderValueAsync(imageName, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(registryAuth))
            request.Headers.TryAddWithoutValidation("X-Registry-Auth", registryAuth);

        using var response = await SendRequestAsync(connection, request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw await CreateRequestExceptionAsync(response, request.Method.Method, request.RequestUri?.AbsolutePath ?? endpoint, cancellationToken).ConfigureAwait(false);

        // The daemon answers a pull with a success as soon as it starts, so a failure is only ever reported in the body.
        // It carries no status code, which is why the classification of a transient failure falls back to the text.
        await ReadProgressAsync(response, "Unable to pull image '" + imageName + "': ", cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string endpoint, HttpContent? content, CancellationToken cancellationToken, HttpStatusCode[]? allowedStatusCodes = null, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, BuildEndpoint(connection, endpoint))
        {
            Content = content,
        };

        var response = await SendRequestAsync(connection, request, completionOption, cancellationToken).ConfigureAwait(false);

        if (response.IsSuccessStatusCode || allowedStatusCodes is not null && Array.IndexOf(allowedStatusCodes, response.StatusCode) >= 0)
            return response;

        using (response)
        {
            throw await CreateRequestExceptionAsync(response, method.Method, request.RequestUri?.AbsolutePath ?? endpoint, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Sends a request. A daemon that cannot be reached is reported like every other failure of the runtime.</summary>
    private async Task<HttpResponseMessage> SendRequestAsync(DockerApiConnection connection, HttpRequestMessage request, HttpCompletionOption completionOption, CancellationToken cancellationToken)
    {
        try
        {
            return await connection.HttpClient.SendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw CreateConnectionException(connection, ex);
        }
    }

    private ContainerRuntimeException CreateConnectionException(DockerApiConnection connection, Exception exception)
        => new($"The communication with the Docker daemon at '{connection.Endpoint.DisplayName}' failed: {GetInnermostMessage(exception)}", this, exception);

    private static string BuildEndpoint(DockerApiConnection connection, string endpoint)
    {
        if (!endpoint.StartsWith('/', StringComparison.Ordinal))
            endpoint = "/" + endpoint;

        return "/v" + connection.ApiVersion + endpoint;
    }

    private async Task<Exception> CreateRequestExceptionAsync(HttpResponseMessage response, string method, string endpoint, CancellationToken cancellationToken)
    {
        string? daemonMessage = null;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var error = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.ErrorResponse, cancellationToken).ConfigureAwait(false);
            daemonMessage = error?.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The body only adds detail to the status: a body that cannot be read must not replace the failure it describes.
        }

        var message = "Docker API request " + method + " " + endpoint + " failed with status " + (int)response.StatusCode + " (" + response.StatusCode.ToString() + ")";
        if (!string.IsNullOrEmpty(daemonMessage))
            message += ": " + daemonMessage;

        return CreateException(message, response.StatusCode);
    }

    private ContainerRuntimeException CreateException(string message, HttpStatusCode? statusCode) => new(message, this, statusCode);

    internal static async IAsyncEnumerable<LogEntry> ReadMultiplexedLogsAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new DockerMultiplexedStreamReader(stream);
        using var standardOutput = new DockerStreamTextBuffer();
        using var standardError = new DockerStreamTextBuffer();
        var isStandardOutputLineStart = true;
        var isStandardErrorLineStart = true;
        while (await reader.ReadFrameAsync(cancellationToken).ConfigureAwait(false))
        {
            var logStream = reader.CurrentStream;
            var buffer = logStream is LogStream.Stderr ? standardError : standardOutput;

            // The daemon sends a long line in several frames, and writes a timestamp at the start of each of them. Only the
            // one at the start of the line is part of the entry.
            ref var isLineStart = ref logStream is LogStream.Stderr ? ref isStandardErrorLineStart : ref isStandardOutputLineStart;
            var payload = reader.CurrentPayload;
            if (!isLineStart && !reader.IsContinuation)
                payload = payload[LogParts.GetTimestampLength(payload)..];

            isLineStart = reader.CurrentPayload[^1] is (byte)'\n';
            buffer.Append(payload, flush: false);
            while (TryReadLogLine(buffer, logStream, out var entry))
            {
                if (entry is not null)
                    yield return entry;
            }
        }

        // The stream ended. Whatever is left was never terminated by a newline, but it is still a log line: a process
        // that writes its readiness marker with 'printf' and no '\n', or that dies mid-line, would otherwise never be
        // reported and every wait strategy watching for it would time out. A stream that ends in the middle of a
        // character still reports what it received.
        foreach (var (logStream, buffer) in new[] { (LogStream.Stdout, standardOutput), (LogStream.Stderr, standardError) })
        {
            buffer.Append([], flush: true);
            while (TryReadLogLine(buffer, logStream, out var entry))
            {
                if (entry is not null)
                    yield return entry;
            }

            if (TryReadTrailingLogLine(buffer, logStream) is { } trailing)
                yield return trailing;
        }
    }

    internal static async Task<(string StandardOutput, string StandardError)> ReadMultiplexedTextAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new DockerMultiplexedStreamReader(stream);
        using var standardOutput = new DockerStreamTextBuffer();
        using var standardError = new DockerStreamTextBuffer();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        while (await reader.ReadFrameAsync(cancellationToken).ConfigureAwait(false))
        {
            var (buffer, builder) = reader.CurrentStream is LogStream.Stderr ? (standardError, stderr) : (standardOutput, stdout);
            AppendText(buffer, builder, reader.CurrentPayload, flush: false);
        }

        AppendText(standardOutput, stdout, [], flush: true);
        AppendText(standardError, stderr, [], flush: true);
        return (stdout.ToString(), stderr.ToString());

        static void AppendText(DockerStreamTextBuffer buffer, StringBuilder builder, ReadOnlySpan<byte> bytes, bool flush)
        {
            buffer.Append(bytes, flush);
            builder.Append(buffer.Pending);
            buffer.Clear();
        }
    }

    /// <summary>Reads the next complete line of a stream. The entry is <see langword="null"/> for an empty line.</summary>
    private static bool TryReadLogLine(DockerStreamTextBuffer buffer, LogStream stream, out LogEntry? entry, bool hasPartTimestamps = false)
    {
        if (!buffer.TryReadLine(out var line))
        {
            entry = null;
            return false;
        }

        entry = ParseLogLine(stream, line, hasPartTimestamps);
        return true;
    }

    /// <summary>Reads what is left of a stream that ended without a newline. Trimming the carriage returns mirrors what <see cref="DockerStreamTextBuffer.TryReadLine"/> does for every other line, which matters when the stream stops between the CR and the LF of a CRLF ending.</summary>
    private static LogEntry? TryReadTrailingLogLine(DockerStreamTextBuffer buffer, LogStream stream, bool hasPartTimestamps = false)
    {
        var line = buffer.PendingLine;
        var entry = buffer.Pending.IsEmpty ? null : ParseLogLine(stream, line, hasPartTimestamps);
        buffer.Clear();
        return entry;
    }

    private static LogEntry? ParseLogLine(LogStream stream, ReadOnlySpan<char> line, bool hasPartTimestamps)
    {
        var spaceIndex = line.IndexOf(' ');
        if (spaceIndex > 0 &&
            DateTimeOffset.TryParse(line[..spaceIndex], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
        {
            var text = line[(spaceIndex + 1)..];
            return new LogEntry(stream, hasPartTimestamps ? LogParts.RemoveTimestamps(text) : text.ToString(), timestamp);
        }

        if (line.IsEmpty)
            return null;

        return new LogEntry(stream, line.ToString(), Timestamp: null);
    }

    private static StringContent CreateJsonContent<T>(T payload, JsonTypeInfo<T> typeInfo)
    {
        var json = JsonSerializer.Serialize(payload, typeInfo);
        return new StringContent(json, Encoding.UTF8, "application/json");
    }

    private async Task<DockerApiConnection> EnsureConnectionOrThrowAsync(CancellationToken cancellationToken)
    {
        return await EnsureConnectionAsync(cancellationToken).ConfigureAwait(false) ?? throw CreateUnavailableRuntimeException(this);
    }

    private async Task<DockerApiConnection?> EnsureConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { } connection)
            return connection;

        Task<DockerApiConnection?> probe;
        lock (_connectionLock)
        {
            if (_connection is { } publishedConnection)
                return publishedConnection;

            // Concurrent callers share the probe in flight, so a burst of tests starting at once opens one connection
            // instead of one each. Only a success is kept: a probe that completed without publishing a connection
            // failed, and a daemon started after it is still detected by the next caller.
            if (_connectionProbe is null || _connectionProbe.IsCompleted)
                _connectionProbe = ProbeConnectionAsync();

            probe = _connectionProbe;
        }

        return await probe.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The certificates are disposed in the finally block, unless the published connection owns them.")]
    private async Task<DockerApiConnection?> ProbeConnectionAsync()
    {
        var discovery = _createDiscovery().Discover();
        var failures = new List<string>(discovery.Diagnostics);
        foreach (var endpoint in discovery.Endpoints)
        {
            DockerApiTransport.TlsCredentials? tls = null;
            try
            {
                if (endpoint.Tls is { } tlsSettings)
                    tls = DockerApiTransport.TlsCredentials.Load(tlsSettings);

                var (connection, failure) = await ProbeEndpointAsync(endpoint, tls).ConfigureAwait(false);
                if (connection is not null)
                {
                    // The connection lives as long as the runtime, and keeps the certificates its client uses.
                    tls = null;
                    _unavailableReason = null;
                    _connection = connection;
                    return connection;
                }

                failures.Add($"{endpoint}: {failure}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                failures.Add($"{endpoint}: cannot load the TLS certificates: {ex.Message}");
            }
            finally
            {
                tls?.Dispose();
            }
        }

        _unavailableReason = failures.Count > 0 ? string.Join(" ", failures) : "No Docker endpoint was found.";
        return null;
    }

    private static async Task<(DockerApiConnection? Connection, string? Failure)> ProbeEndpointAsync(DockerApiTransport.Endpoint endpoint, DockerApiTransport.TlsCredentials? tls)
    {
        HttpClient? candidateClient = null;
        try
        {
            candidateClient = DockerApiTransport.CreateClient(endpoint, tls);
            using var cts = new CancellationTokenSource(ProbeTimeout);
            using var versionResponse = await candidateClient.GetAsync("/version", cts.Token).ConfigureAwait(false);
            if (!versionResponse.IsSuccessStatusCode)
                return (null, string.Create(CultureInfo.InvariantCulture, $"GET /version returned {(int)versionResponse.StatusCode}."));

            await using var stream = await versionResponse.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            var version = await JsonSerializer.DeserializeAsync(stream, DockerApiJsonContext.Default.Version, cts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(version?.ApiVersion))
                return (null, "GET /version did not return an API version.");

            // The client and the API version are published together, so a caller that sees the connection sees both.
            var connection = new DockerApiConnection(candidateClient, tls, version.ApiVersion, endpoint, string.Equals(version.Os, "windows", StringComparison.OrdinalIgnoreCase));
            candidateClient = null;
            return (connection, null);
        }
        catch (OperationCanceledException)
        {
            return (null, "the daemon did not answer within " + ProbeTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or IOException or JsonException)
        {
            return (null, GetInnermostMessage(ex));
        }
        finally
        {
            candidateClient?.Dispose();
        }
    }

    private static string GetInnermostMessage(Exception exception)
    {
        while (exception.InnerException is { } inner)
            exception = inner;

        return exception.Message;
    }

    /// <summary>Why the last probe did not find a daemon, listing every endpoint it tried; <see langword="null"/> once a daemon answered.</summary>
    internal override string? UnavailableReason => _unavailableReason;

    /// <summary>The daemon the runtime talks to, connecting to it first if needed.</summary>
    internal async Task<DockerApiTransport.Endpoint> GetEndpointAsync(CancellationToken cancellationToken)
    {
        var connection = await EnsureConnectionOrThrowAsync(cancellationToken).ConfigureAwait(false);
        return connection.Endpoint;
    }

    /// <summary>The endpoint the runtime talks to, published as a single value so that a caller never sees a client without its API version.</summary>
    /// <param name="IsWindowsDaemon">Whether the daemon runs Windows containers, which cannot publish a port on a specific host address.</param>
    /// <param name="Tls">The certificates of the TLS connections to the daemon, shared by <paramref name="HttpClient"/> and the connections of the standard input of an exec.</param>
    private sealed record DockerApiConnection(HttpClient HttpClient, DockerApiTransport.TlsCredentials? Tls, string ApiVersion, DockerApiTransport.Endpoint Endpoint, bool IsWindowsDaemon);
}
