using System.Buffers.Text;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Meziantou.Framework;

/// <summary>Ensures that only a single instance of an application can run at a time and provides communication between instances.</summary>
/// <example>
/// Basic usage:
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/SingleInstanceConsoleAppSample/SingleInstanceExamples.cs" ref:region="SingleInstance_BasicUsage" ref:dedent="true">
/// var applicationId = new Guid("dfae4e70-179f-4726-aa98-00a832315f5a");
/// using var singleInstance = new SingleInstance(applicationId);
///
/// // Subscribe before calling StartApplication, otherwise a notification raised
/// // between the server starting and the handler being attached is dropped.
/// singleInstance.NewInstance += (sender, e) =&gt;
/// {
///     // Handle notification from another instance
///     Console.WriteLine($"New instance started with {e.Arguments.Length} arguments");
/// };
///
/// if (singleInstance.StartApplication())
/// {
///     // This is the first instance
/// }
/// else
/// {
///     // Notify the first instance
///     singleInstance.NotifyFirstInstance(args);
/// }
/// </code>
/// </example>
public sealed class SingleInstance(Guid applicationId) : IDisposable
{
    private static readonly TimeSpan ListenerRetryDelay = TimeSpan.FromMilliseconds(20);

    private static readonly TimeSpan PipeSearchDelay = TimeSpan.FromMilliseconds(10);

    // Enough for the clients of the previous first instance to close their connection
    private static readonly TimeSpan PipeReleaseTimeout = TimeSpan.FromSeconds(1);

    // The message is written even when the connection used all of the timeout, or when the timeout is zero
    private static readonly TimeSpan MinimumWriteTimeout = TimeSpan.FromMilliseconds(100);

    private readonly Lock _lock = new();
    private readonly Lock _disposeLock = new();
    private readonly CancellationTokenSource _disposeCancellationTokenSource = new();

    // The server that waits for a client, and the ones that are receiving a message
    private readonly HashSet<NamedPipeServerStream> _servers = [];
    private MutexOwner? _mutex;
    private string? _serverPipeName;
    private bool _disposed;

    /// <summary>
    /// Occurs when another instance of the application attempts to start.
    /// </summary>
    /// <remarks>The event is raised on a thread-pool thread. It is not raised for the notifications that are still being received when the object is disposed.</remarks>
    public event EventHandler<SingleInstanceEventArgs>? NewInstance;

    /// <summary>Gets the names of the pipe that the first instance can listen on, by order of preference.</summary>
    internal IReadOnlyList<string> PipeNames => field ??= GetPipeNames(applicationId);

    /// <summary>Gets or sets the maximum duration to receive the message of an instance once it is connected.</summary>
    internal TimeSpan NotificationReadTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Gets or sets a value indicating whether to start a named pipe server to receive notifications from other instances.</summary>
    /// <value>
    /// <see langword="true"/> to start the server; otherwise, <see langword="false"/>. The default is <see langword="true"/>.
    /// </value>
    public bool StartServer { get; set; } = true;

    /// <summary>Gets or sets the timeout for notifying the first instance: connecting to it and sending the message.</summary>
    /// <value>The timeout. The default is 3 seconds.</value>
    public TimeSpan ClientConnectionTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Computes the name of the mutex that decides which process is the first instance.</summary>
    private static string GetMutexName(Guid applicationId)
    {
        // On Windows the "Local\" prefix scopes the mutex to the logon session, which is exactly the wanted scope.
        // On Unix it scopes it to the process session (getsid), which changes from one terminal or launcher to the
        // next: every launch would then believe it is the first instance. "Global\" is the only prefix that spans
        // sessions there, and its backing directory can be shared by every user of the machine, so the scope that
        // "Local\" gives for free on Windows has to be written into the name instead.
        return OperatingSystem.IsWindows()
            ? @"Local\Mutex" + applicationId.ToString()
            : @"Global\" + GetUserScopedName(applicationId);
    }

    /// <summary>Computes the names of the pipe that the first instance can listen on, by order of preference.</summary>
    private static IReadOnlyList<string> GetPipeNames(Guid applicationId)
    {
        // On Unix a pipe is a Unix domain socket, and .NET accepts its path as the name of the pipe. The path has a small
        // maximum length, hence the compact name rather than the readable Windows one.
        return OperatingSystem.IsWindows()
            ? [$@"Local\Pipe_{applicationId}_{GetSessionId().ToString(CultureInfo.InvariantCulture)}"]
            : UnixSocketPath.GetCandidates(GetUserScopedName(applicationId));
    }

    /// <summary>Builds a short, file-name-safe name that identifies the application for the current user only.</summary>
    private static string GetUserScopedName(Guid applicationId)
    {
        Span<byte> applicationIdBytes = stackalloc byte[16];
        _ = applicationId.TryWriteBytes(applicationIdBytes);

        // The user name can be arbitrarily long and is not necessarily a valid file name, so only a prefix of its hash
        // is used. It separates users, it is not a secret, so 48 bits is plenty.
        Span<byte> userNameHash = stackalloc byte[32];
        _ = SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName), userNameHash);

        return Base64Url.EncodeToString(applicationIdBytes) + "_" + Base64Url.EncodeToString(userNameHash[..6]);
    }

    private static int GetSessionId()
    {
        using var currentProcess = Process.GetCurrentProcess();
        return currentProcess.SessionId;
    }

    /// <summary>Attempts to start the application as the first instance.</summary>
    /// <returns>
    /// <see langword="true"/> if this is the first instance and the application can start; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="IOException">
    /// The operating system does not allow to create the mutex that detects the other instances, or to listen for their notifications.
    /// The application is not registered as the first instance: another call tries again.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The mutex that detects the other instances exists, but the user cannot access it. For instance, the first instance runs with higher privileges.
    /// </exception>
    /// <remarks>
    /// If this method returns <see langword="true"/>, the application should continue running and can receive notifications from other instances through the <see cref="NewInstance"/> event.
    /// It stays the first instance until <see cref="Dispose"/> is called or the process ends, even if the thread that called this method ends.
    /// If this method returns <see langword="false"/>, the application should call <see cref="NotifyFirstInstance"/> to notify the first instance and then exit.
    /// The instance is scoped to the current user: two users of the same machine can each run their own instance.
    /// </remarks>
    public bool StartApplication()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // A successful start is remembered and replayed
            if (_mutex is not null)
                return true;

            MutexOwner? mutex = null;
            try
            {
                mutex = MutexOwner.TryAcquire(GetMutexName(applicationId));
                if (mutex is null)
                    return false;

                if (StartServer)
                {
                    var server = CreateFirstServer();
                    var cancellationToken = _disposeCancellationTokenSource.Token;
                    _ = Task.Run(() => RunServerAsync(server, cancellationToken), CancellationToken.None);
                }

                _mutex = mutex;
                mutex = null;
                return true;
            }
            finally
            {
                // Without its server, this instance would prevent the others from starting and ignore their notifications
                mutex?.Dispose();
            }
        }
    }

    /// <summary>Creates the first server, and selects the name of the pipe. The caller must hold <see cref="_lock"/>.</summary>
    private NamedPipeServerStream CreateFirstServer()
    {
        Exception? exception = null;
        foreach (var pipeName in PipeNames)
        {
            try
            {
                var server = CreateFirstServer(pipeName);
                _serverPipeName = pipeName;
                return server;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
            {
                // On Unix, some file systems do not support sockets
                exception ??= ex;
            }
        }

        throw new IOException("Cannot listen for the notifications of the other instances: " + (exception?.Message ?? "the path of the socket is too long."), exception);
    }

    private NamedPipeServerStream CreateFirstServer(string pipeName)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return CreateServer(pipeName);
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && Stopwatch.GetElapsedTime(startTimestamp) < PipeReleaseTimeout)
            {
                // Windows keeps the pipe of the previous first instance until its last client closes the connection
                Thread.Sleep(PipeSearchDelay);
            }
        }
    }

    /// <summary>Creates a server that clients can connect to. The caller must hold <see cref="_lock"/>.</summary>
    private NamedPipeServerStream CreateServer(string pipeName)
    {
        // Message mode is a Windows concept. Byte mode is enough on both: a client opens a connection, writes exactly
        // one message, and closes it, so the end of the message is the end of the stream.
        var transmissionMode = PipeTransmissionMode.Byte;

        // On Windows, waiting on a pipe that is not asynchronous blocks a thread, and closing the pipe does not stop the wait
        var options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        if (OperatingSystem.IsWindows())
        {
            transmissionMode = PipeTransmissionMode.Message;

            // All the servers of a pipe have the access rights of the first one. Without this option, the server would join a
            // pipe that another program created with the same name, and ignore CurrentUserOnly.
            if (_servers.Count is 0)
            {
                options |= PipeOptions.FirstPipeInstance;
            }
        }

        var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.In,
                NamedPipeServerStream.MaxAllowedServerInstances,
                transmissionMode,
                options);
        _servers.Add(server);
        return server;
    }

    private NamedPipeServerStream? TryCreateServer()
    {
        lock (_lock)
        {
            if (_disposed || _serverPipeName is null)
                return null;

            try
            {
                return CreateServer(_serverPipeName);
            }
            catch (Exception)
            {
                // The caller tries again
                return null;
            }
        }
    }

    private void CloseServer(NamedPipeServerStream server)
    {
        // On Unix, closing the last server deletes the socket. This must not happen after Dispose releases the mutex,
        // because the socket would be the one of the next instance.
        lock (_lock)
        {
            _servers.Remove(server);

            // Also when Dispose already closed the server. On Unix, a connection that is accepted at the same time is attached
            // to the closed server, and stays open until the server is closed again. This does not delete the socket again.
            server.Dispose();
        }
    }

    private async Task RunServerAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        while (true)
        {
            var connected = await TryWaitForConnectionAsync(server, cancellationToken).ConfigureAwait(false);

            // The next server is created before the message is read, so a slow client does not delay the others, and
            // before the current server is closed, because on Unix closing the last server disconnects the waiting clients.
            var nextServer = TryCreateServer();
            if (connected)
            {
                _ = ReceiveNotificationAsync(server, cancellationToken);
            }
            else
            {
                CloseServer(server);

                // Keeps the loop from spinning when the connections always fail. The next server already accepts the clients.
                await Task.Delay(ListenerRetryDelay, CancellationToken.None).ConfigureAwait(false);
            }

            while (nextServer is null)
            {
                if (cancellationToken.IsCancellationRequested)
                    return;

                await Task.Delay(ListenerRetryDelay, CancellationToken.None).ConfigureAwait(false);
                nextServer = TryCreateServer();
            }

            server = nextServer;
        }
    }

    private static async Task<bool> TryWaitForConnectionAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        try
        {
            await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            // Either Dispose was called, or the client gave up before the connection was established
            return false;
        }
    }

    private async Task ReceiveNotificationAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        SingleInstanceEventArgs? eventArgs;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(NotificationReadTimeout);

            using var message = new MemoryStream();
            try
            {
                await server.CopyToAsync(message, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The client did not close the connection in time, but the message can be complete. A truncated one is ignored.
            }

            message.Position = 0;
            eventArgs = NotificationMessage.Read(message);
        }
        catch (Exception)
        {
            // Dispose was called, the connection failed, or the message is too large
            eventArgs = null;
        }
        finally
        {
            CloseServer(server);
        }

        if (eventArgs is not null)
        {
            // Not raised from this task, which nobody observes: the exception of a subscriber would be lost
            ThreadPool.QueueUserWorkItem(RaiseNewInstance, eventArgs, preferLocal: false);
        }
    }

    private void RaiseNewInstance(SingleInstanceEventArgs eventArgs)
    {
        if (_disposeCancellationTokenSource.IsCancellationRequested)
            return;

        NewInstance?.Invoke(this, eventArgs);
    }

    /// <summary>Notifies the first instance of the application that another instance is attempting to start.</summary>
    /// <param name="args">The command-line arguments to send to the first instance.</param>
    /// <returns>
    /// <see langword="true"/> if the notification was sent successfully; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The first instance must have <see cref="StartServer"/> set to <see langword="true"/> to receive notifications.
    /// The method returns <see langword="false"/> after <see cref="ClientConnectionTimeout"/> if the first instance does not accept the connection or does not read the message.
    /// The operating system can keep a short message until the first instance reads it, so <see langword="true"/> does not mean that the first instance is responding.
    /// Failing to reach the first instance is reported by returning <see langword="false"/> instead of throwing.
    /// A notification has at most 65,536 arguments: the method returns <see langword="false"/> without sending anything when <paramref name="args"/> has more.
    /// </remarks>
    public bool NotifyFirstInstance(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        // The first instance would ignore the message
        if (args.Length > NotificationMessage.MaxArgumentCount)
            return false;

        var message = NotificationMessage.Create(Environment.ProcessId, args);
        try
        {
            var timeout = GetClientTimeoutInMilliseconds();
            var startTimestamp = Stopwatch.GetTimestamp();

            var pipeName = FindPipeName(timeout);
            if (pipeName is null)
                return false;

            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(timeout is Timeout.Infinite ? timeout : Math.Max(0, timeout - (int)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds));

            using var writeTimeout = new CancellationTokenSource();
            if (timeout != Timeout.Infinite)
            {
                var remaining = TimeSpan.FromMilliseconds(timeout) - Stopwatch.GetElapsedTime(startTimestamp);
                writeTimeout.CancelAfter(remaining > MinimumWriteTimeout ? remaining : MinimumWriteTimeout);
            }

            client.WriteAsync(message, writeTimeout.Token).AsTask().GetAwaiter().GetResult();
            return true;
        }
        catch (TimeoutException)
        {
            // The first instance did not accept the connection in time
            return false;
        }
        catch (OperationCanceledException)
        {
            // The first instance accepted the connection, but did not read the message in time
            return false;
        }
        catch (IOException)
        {
            // The first instance stopped listening while the message was being sent
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // The pipe exists but is not accessible from this process
            return false;
        }
        catch (SocketException)
        {
            // On Unix the pipe is a Unix domain socket. Anything left over at its path by a previous run, or a peer
            // that goes away mid-write, surfaces as a socket error instead of an IOException.
            return false;
        }
    }

    /// <summary>Finds the pipe that the first instance listens on, and waits for it when there is none yet.</summary>
    private string? FindPipeName(int timeout)
    {
        // The name does not depend on the first instance on Windows
        if (OperatingSystem.IsWindows())
            return PipeNames[0];

        var startTimestamp = Stopwatch.GetTimestamp();
        while (PipeNames.Count > 0)
        {
            var pipeName = PipeNames.FirstOrDefault(File.Exists);
            if (pipeName is not null)
                return pipeName;

            if (timeout is not Timeout.Infinite && Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds >= timeout)
                return null;

            Thread.Sleep(PipeSearchDelay);
        }

        return null;
    }

    private int GetClientTimeoutInMilliseconds()
    {
        if (ClientConnectionTimeout == Timeout.InfiniteTimeSpan)
            return Timeout.Infinite;

        var milliseconds = ClientConnectionTimeout.TotalMilliseconds;
        return milliseconds <= 0 ? 0 : (int)Math.Min(milliseconds, int.MaxValue);
    }

    /// <summary>
    /// Releases all resources used by the <see cref="SingleInstance"/> object.
    /// </summary>
    /// <remarks>
    /// The notifications stop, and another instance can become the first one as soon as this method returns.
    /// A handler of <see cref="NewInstance"/> that is already running is not interrupted. This method can be called from any thread.
    /// </remarks>
    public void Dispose()
    {
        // When several threads call this method, each of them returns once the mutex is released
        lock (_disposeLock)
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                _disposed = true;
            }

            // Not under _lock: the continuations of the canceled operations can run here
            _disposeCancellationTokenSource.Cancel();

            MutexOwner? mutex;
            lock (_lock)
            {
                foreach (var server in _servers)
                {
                    server.Dispose();
                }

                _servers.Clear();
                mutex = _mutex;
                _mutex = null;
            }

            // Last, because the next instance uses the same pipe name
            mutex?.Dispose();
            _disposeCancellationTokenSource.Dispose();
        }
    }
}
