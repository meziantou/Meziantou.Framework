using System.Diagnostics;
using System.Net.Sockets;
using Meziantou.Framework.TemporaryContainers.Internals;
using Meziantou.Framework.TemporaryContainers.Strategies;

namespace Meziantou.Framework.TemporaryContainers;

/// <summary>A watchdog container that removes the containers, images and volumes of the current session when this process goes away, including when it is killed and cannot run its own cleanup.</summary>
/// <remarks>Dispose the instance to stop the watchdog. A clean disposal removes the watchdog before it can remove anything, so the resources the process still owns are left to their own disposal.</remarks>
public sealed class ContainerReaper : IAsyncDisposable
{
    private const int ReaperPort = 8080;

    // The watchdog answers "ACK\n"; a longer line is not an acknowledgement, so there is no need to read all of it.
    private const int MaxAnswerLength = 64;

    // The watchdog answers as soon as it is reachable; the timeout only matters when it never becomes reachable.
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(30);

    private readonly TemporaryContainer _container;
    private readonly int _hostPort;
    private readonly CancellationTokenSource _monitorCancellation = new();
    private readonly Task _monitor;
    private TcpClient _client;
    private bool _disposed;

    private ContainerReaper(TemporaryContainer container, int hostPort, TcpClient client, string sessionId)
    {
        _container = container;
        _hostPort = hostPort;
        _client = client;
        SessionId = sessionId;
        _monitor = MonitorConnectionAsync(_monitorCancellation.Token);
    }

    /// <summary>Gets the session the watchdog removes the resources of.</summary>
    public string SessionId { get; }

    /// <summary>Gets the id of the watchdog container.</summary>
    public string ContainerId => _container.Id;

    internal static async Task<ContainerReaper> StartAsync(ContainerRuntime runtime, ContainerReaperOptions options, string socketPath, CancellationToken cancellationToken)
    {
        // The watchdog exits once it removed the resources of the session, and nobody is left to remove its container
        var container = CreateContainer(runtime, options, socketPath, autoRemove: true);
        try
        {
            return await ConnectAsync(container, options, HandshakeTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ContainerRuntimeException && !cancellationToken.IsCancellationRequested)
        {
            bool isRemoved;
            try
            {
                isRemoved = container.HasId && await IsRemovedAsync(container, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                await container.DisposeAsync().ConfigureAwait(false);
            }

            if (!isRemoved)
                throw;
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        // The watchdog stopped at once and its logs were removed with it: start it again to report them
        container = CreateContainer(runtime, options, socketPath, autoRemove: false);
        try
        {
            return await ConnectAsync(container, options, HandshakeTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<bool> IsRemovedAsync(TemporaryContainer container, CancellationToken cancellationToken)
    {
        try
        {
            // The runtime removes the container a short time after it stopped
            for (var i = 0; i < 20; i++)
            {
                if (!await container.ExistsAsync(cancellationToken).ConfigureAwait(false))
                    return true;

                if (await container.InspectAsync(cancellationToken).ConfigureAwait(false) is { State: ContainerState.Running })
                    return false;

                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
            }

            return false;
        }
        catch (ContainerRuntimeException)
        {
            // Removed between the two requests
            return true;
        }
    }

    private static TemporaryContainer CreateContainer(ContainerRuntime runtime, ContainerReaperOptions options, string socketPath, bool autoRemove)
    {
        var definition = new ContainerDefinition(options.Image)
        {
            Runtime = runtime,

            // The watchdog watches the session; being part of it would make it remove itself in the middle of its own
            // sweep. It still carries the other library labels, so a leftover watchdog is collected by a later cleanup.
            SessionOwned = false,
            AutoRemove = autoRemove,
        };

        definition.Environment.Add("RYUK_PORT", ReaperPort.ToString(CultureInfo.InvariantCulture));
        definition.Environment.Add("RYUK_CONNECTION_TIMEOUT", FormatDuration(options.ConnectionTimeout));
        definition.Environment.Add("RYUK_RECONNECTION_TIMEOUT", FormatDuration(options.ReconnectionTimeout));
        definition.Mounts.AddBindMount(socketPath, "/var/run/docker.sock");

        // The watchdog reads its filters from whoever connects, and removes what they match with the daemon socket, so
        // its port is only published on the loopback address.
        definition.Ports.Add(new ContainerPort(ReaperPort));

        // The handshake retries until the watchdog answers. This wait reports a watchdog that exits, with its logs.
        definition.WaitStrategies.Add(new PortWaitStrategy(ReaperPort, PortWaitStrategy.ShortProbeDuration));
        return definition.CreateContainer();
    }

    internal static async Task<ContainerReaper> ConnectAsync(TemporaryContainer container, ContainerReaperOptions options, TimeSpan handshakeTimeout, CancellationToken cancellationToken)
    {
        await container.StartAsync(cancellationToken).ConfigureAwait(false);

        var hostPort = container.GetMappedPort(ReaperPort);
        var sessionId = options.SessionId ?? SessionIdentity.Current.SessionId;
        var client = await ConnectAsync(hostPort, sessionId, handshakeTimeout, cancellationToken).ConfigureAwait(false);
        return new ContainerReaper(container, hostPort, client, sessionId);
    }

    /// <summary>Connects to the watchdog and registers the session, retrying until it answers.</summary>
    /// <remarks>The port forwarder of the runtime accepts connections as soon as the port is published, and resets them until the container is actually reachable, so a single attempt says nothing about the watchdog being up.</remarks>
    /// <exception cref="TimeoutException">The watchdog, or the port forwarder, accepted a connection and did not answer.</exception>
    internal static async Task<TcpClient> ConnectAsync(int port, string sessionId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            return await ConnectCoreAsync(port, sessionId, timeout, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"The reaper did not answer within {timeout.TotalSeconds} seconds."), ex);
        }
    }

    private static async Task<TcpClient> ConnectCoreAsync(int port, string sessionId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync("127.0.0.1", port, cancellationToken).ConfigureAwait(false);
                await SendFilterAsync(client, sessionId, cancellationToken).ConfigureAwait(false);
                return client;
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException && elapsed.Elapsed < timeout)
            {
                client.Dispose();
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    /// <summary>Registers the resources to remove. The watchdog reads one URL-encoded query string per line and answers each one with an acknowledgement.</summary>
    internal static async Task SendFilterAsync(TcpClient client, string sessionId, CancellationToken cancellationToken)
    {
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(BuildFilter(sessionId)), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        await ReadAcknowledgementAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the answer of the watchdog to a filter line, and throws unless it is an acknowledgement.</summary>
    /// <remarks>The answer is one line, which a port forwarder (the proxy of Docker Desktop, an SSH tunnel) can deliver in several pieces. It is read one byte at a time, so the newline is consumed and nothing after it is: the rest of the stream belongs to the monitor of the connection.</remarks>
    internal static async Task ReadAcknowledgementAsync(Stream stream, CancellationToken cancellationToken)
    {
        var answer = new byte[MaxAnswerLength];
        var length = 0;
        while (length < answer.Length)
        {
            if (await stream.ReadAsync(answer.AsMemory(length, 1), cancellationToken).ConfigureAwait(false) == 0)
            {
                if (length == 0)
                    throw new IOException("The reaper closed the connection without answering.");

                break;
            }

            if (answer[length] == (byte)'\n')
                break;

            length++;
        }

        var response = Encoding.UTF8.GetString(answer, 0, length).Trim();
        if (!string.Equals(response, "ACK", StringComparison.Ordinal))
            throw new InvalidOperationException($"The reaper did not acknowledge the filter. It answered '{response}'.");
    }

    /// <summary>Builds the filter line that selects the resources of a session: <c>label=&lt;name&gt;=&lt;value&gt;</c>, with the label URL-encoded as a single query value.</summary>
    internal static string BuildFilter(string sessionId)
        => "label=" + Uri.EscapeDataString(ResourceLabels.SessionId + "=" + sessionId) + "\n";

    /// <summary>Watches the connection to the watchdog. The watchdog removes the resources of the session once the connection is gone for longer than its reconnection timeout, so a connection dropped while this process is alive (a restart of the port forwarder, a laptop that went to sleep) is opened again at once.</summary>
    private async Task MonitorConnectionAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[64];
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // The watchdog sends nothing after its acknowledgement, so a read only returns when the connection ends.
                if (await _client.GetStream().ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0)
                    continue;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
            }

            try
            {
                var client = await ConnectAsync(_hostPort, SessionId, HandshakeTimeout, cancellationToken).ConfigureAwait(false);
                var previous = _client;
                _client = client;
                previous.Dispose();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or TimeoutException)
            {
                // The watchdog is gone for good (its container was removed): there is nothing left to reconnect to.
                return;
            }
        }
    }

    /// <summary>Formats a duration the way Go parses it, which is what the watchdog expects. Sub-second values are written in milliseconds so they do not end up as "0s".</summary>
    internal static string FormatDuration(TimeSpan value)
        => value.Ticks % TimeSpan.TicksPerSecond == 0
            ? ((long)value.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s"
            : ((long)value.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + "ms";

    /// <summary>Simulates the death of this process for the watchdog, by closing the connection without reconnecting. Only the tests use it.</summary>
    internal async Task AbandonConnectionAsync()
    {
        await _monitorCancellation.CancelAsync().ConfigureAwait(false);
        await _monitor.ConfigureAwait(false);
        _client.Dispose();
    }

    /// <summary>Stops the watchdog. The watchdog container is removed first, so it cannot remove the resources that are still in use.</summary>
    /// <returns>A task that completes once the watchdog is stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;

        // The monitor is stopped first, and the connection is kept open until the watchdog is gone: the watchdog must
        // neither see this process leave nor a new connection while it is being removed.
        await _monitorCancellation.CancelAsync().ConfigureAwait(false);
        try
        {
            await _monitor.ConfigureAwait(false);
        }
        catch
        {
            // The monitor only ever reconnects: a failure there cannot matter once the watchdog is stopped.
        }

        try
        {
            await _container.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cleanup: ignore failures during disposal.
        }

        _client.Dispose();
        _monitorCancellation.Dispose();
    }
}
