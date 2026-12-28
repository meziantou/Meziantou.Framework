using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public sealed class SingleInstanceTests
{
    [Fact]
    public async Task TestSingleInstance_NotifyFirstInstance()
    {
        var applicationId = Guid.NewGuid();
        using var singleInstance = new SingleInstance(applicationId);

        var events = new List<SingleInstanceEventArgs>();
        var senders = new List<object?>();
        var bothReceived = new TaskCompletionSource();

        // Subscribed before StartApplication, so no notification can arrive unobserved
        singleInstance.NewInstance += SingleInstance_NewInstance;

        Assert.True(singleInstance.StartApplication());
        Assert.True(singleInstance.NotifyFirstInstance(["a", "b", "c"]));
        Assert.True(singleInstance.NotifyFirstInstance(["123"]));

        await bothReceived.Task.WaitAsync(TimeSpan.FromSeconds(30));

        lock (events)
        {
            Assert.HasCount(2, events);
            Assert.All(senders, sender => Assert.Equal(singleInstance, sender));

            var orderedEvents = events.OrderBy(args => args.Arguments.Length).ToList();
            Assert.Equal(["123"], orderedEvents[0].Arguments);
            Assert.Equal(["a", "b", "c"], orderedEvents[1].Arguments);
        }

        void SingleInstance_NewInstance(object? sender, SingleInstanceEventArgs e)
        {
            lock (events)
            {
                senders.Add(sender);
                events.Add(e);
                if (events.Count is 2)
                {
                    bothReceived.TrySetResult();
                }
            }
        }
    }

    [Fact]
    public async Task TestSingleInstance_ReceiveNotification()
    {
        #region SingleInstance_ReceiveNotification
        var applicationId = Guid.NewGuid();

        using var firstInstance = new SingleInstance(applicationId);
        var notification = new TaskCompletionSource<SingleInstanceEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        firstInstance.NewInstance += (sender, e) => notification.TrySetResult(e);
        Assert.True(firstInstance.StartApplication());

        // Usually done by another process started with the same application id
        using var secondInstance = new SingleInstance(applicationId);
        Assert.True(secondInstance.NotifyFirstInstance(["open", "report.txt"]));

        var received = await notification.Task;
        Assert.Equal(["open", "report.txt"], received.Arguments);
        Assert.Equal(Environment.ProcessId, received.ProcessId);
        #endregion
    }

    [Fact]
    public void TestSingleInstance_NotifyFirstInstanceFailure()
    {
        #region SingleInstance_NotifyFailure
        using var singleInstance = new SingleInstance(Guid.NewGuid())
        {
            // Wait at most 1 second for the first instance to accept the connection and read the message (the default is 3 seconds)
            ClientConnectionTimeout = TimeSpan.FromSeconds(1),
        };

        // No instance is listening: NotifyFirstInstance returns false instead of throwing
        Assert.False(singleInstance.NotifyFirstInstance(["open", "report.txt"]));
        #endregion
    }

    [Fact]
    public void TestSingleInstance_NotifyFirstInstanceReturnsFalseWhenNobodyIsListening()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid())
        {
            ClientConnectionTimeout = TimeSpan.FromMilliseconds(200),
        };

        Assert.False(singleInstance.NotifyFirstInstance(["a", "b"]));
    }

    [Fact]
    public void TestSingleInstance_ServerIsStartedByDefault()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid());

        Assert.True(singleInstance.StartServer);
        Assert.True(singleInstance.StartApplication());
    }

    [Fact]
    public void TestSingleInstance()
    {
        var applicationId = Guid.NewGuid();
        using var singleInstance = new SingleInstance(applicationId)
        {
            StartServer = false,
        };
        Assert.True(singleInstance.StartApplication());
        Assert.True(singleInstance.StartApplication());

        // The lock belongs to the object, not to the thread that called StartApplication
        using var singleInstance2 = new SingleInstance(applicationId);
        Assert.False(singleInstance2.StartApplication());
    }

    [Fact]
    public async Task TestSingleInstance_MalformedMessagesDoNotStopTheServer()
    {
        var applicationId = Guid.NewGuid();
        using var singleInstance = new SingleInstance(applicationId);

        var events = new List<SingleInstanceEventArgs>();
        var received = new TaskCompletionSource();
        singleInstance.NewInstance += (sender, e) =>
        {
            lock (events)
            {
                events.Add(e);
            }

            received.TrySetResult();
        };

        Assert.True(singleInstance.StartApplication());

        // Connects and disconnects without writing anything
        await SendRawMessageAsync(singleInstance.PipeNames[0], []);

        // Announces far more arguments than the payload contains
        await SendRawMessageAsync(singleInstance.PipeNames[0], [1, .. BitConverter.GetBytes(42), .. BitConverter.GetBytes(int.MaxValue)]);

        // Announces a negative argument count
        await SendRawMessageAsync(singleInstance.PipeNames[0], [1, .. BitConverter.GetBytes(42), .. BitConverter.GetBytes(-1)]);

        // Stops in the middle of the arguments
        await SendRawMessageAsync(singleInstance.PipeNames[0], [1, .. BitConverter.GetBytes(42), .. BitConverter.GetBytes(2)]);

        // Unknown message type
        await SendRawMessageAsync(singleInstance.PipeNames[0], [0xFF]);

        // None of the above may take the process down or stop the server
        Assert.True(singleInstance.NotifyFirstInstance(["still", "alive"]));
        await received.Task.WaitAsync(TimeSpan.FromSeconds(30));

        lock (events)
        {
            var args = Assert.Single(events);
            Assert.Equal(["still", "alive"], args.Arguments);
        }
    }

    [Fact]
    public void TestSingleInstance_StartApplicationAfterDisposeThrows()
    {
        var singleInstance = new SingleInstance(Guid.NewGuid())
        {
            StartServer = false,
        };
        Assert.True(singleInstance.StartApplication());
        singleInstance.Dispose();

        Assert.Throws<ObjectDisposedException>(() => _ = singleInstance.StartApplication());
    }

    [Fact]
    public void TestSingleInstance_DisposeIsIdempotent()
    {
        var singleInstance = new SingleInstance(Guid.NewGuid())
        {
            StartServer = false,
        };
        Assert.True(singleInstance.StartApplication());

        singleInstance.Dispose();
        singleInstance.Dispose();
    }

    [Fact]
    public void TestSingleInstance_StaysTheFirstInstanceWhenTheStartingThreadEnds()
    {
        var applicationId = Guid.NewGuid();
        using var firstInstance = new SingleInstance(applicationId) { StartServer = false };
        Assert.True(RunOnNewThread(firstInstance.StartApplication));

        using var secondInstance = new SingleInstance(applicationId) { StartServer = false };
        Assert.False(secondInstance.StartApplication());
        Assert.False(RunOnNewThread(secondInstance.StartApplication));
        Assert.True(firstInstance.StartApplication());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestSingleInstance_AnotherInstanceCanStartAfterDispose(bool startServer)
    {
        var applicationId = Guid.NewGuid();
        using var firstInstance = new SingleInstance(applicationId) { StartServer = startServer };
        Assert.True(firstInstance.StartApplication());

        // Still alive when the first instance is disposed
        using var secondInstance = new SingleInstance(applicationId) { StartServer = startServer };
        Assert.False(secondInstance.StartApplication());

        RunOnNewThread(() =>
        {
            firstInstance.Dispose();
            return true;
        });

        using var thirdInstance = new SingleInstance(applicationId) { StartServer = startServer };
        var received = new TaskCompletionSource<SingleInstanceEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        thirdInstance.NewInstance += (sender, e) => received.TrySetResult(e);
        Assert.True(thirdInstance.StartApplication());
        Assert.False(secondInstance.StartApplication());

        if (startServer)
        {
            Assert.True(secondInstance.NotifyFirstInstance(["a"]));
            var eventArgs = await received.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(["a"], eventArgs.Arguments);
        }
    }

    [Fact]
    public async Task TestSingleInstance_DisposeFromTheEventHandler()
    {
        var applicationId = Guid.NewGuid();
        using var firstInstance = new SingleInstance(applicationId);
        var disposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        firstInstance.NewInstance += (sender, e) =>
        {
            firstInstance.Dispose();
            disposed.SetResult();
        };
        Assert.True(firstInstance.StartApplication());

        using var secondInstance = new SingleInstance(applicationId);
        Assert.False(secondInstance.StartApplication());
        Assert.True(secondInstance.NotifyFirstInstance([]));
        await disposed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(secondInstance.StartApplication());
    }

    [Fact]
    public async Task TestSingleInstance_DisposeClosesThePipe()
    {
        var singleInstance = new SingleInstance(Guid.NewGuid());
        Assert.True(singleInstance.StartApplication());
        Assert.True(PipeExists(singleInstance.PipeNames[0]));

        // One pipe receives a message, another one waits for a client
        using var client = new NamedPipeClientStream(".", singleInstance.PipeNames[0], PipeDirection.Out);
        await client.ConnectAsync(30_000);
        await client.WriteAsync(new byte[] { 1 });

        singleInstance.Dispose();
        Assert.False(PipeExists(singleInstance.PipeNames[0]));

        static bool PipeExists(string name) => OperatingSystem.IsWindows()
            ? Directory.GetFiles(@"\\.\pipe\").Contains(@"\\.\pipe\" + name, StringComparer.OrdinalIgnoreCase)
            : File.Exists(name);
    }

    [Fact]
    public async Task TestSingleInstance_NewInstanceIsNotRaisedAfterDispose()
    {
        var singleInstance = new SingleInstance(Guid.NewGuid());
        var raised = false;
        singleInstance.NewInstance += (sender, e) => Volatile.Write(ref raised, true);
        Assert.True(singleInstance.StartApplication());

        var message = NotificationMessage.Create(processId: 42, ["a"]);
        using (var client = new NamedPipeClientStream(".", singleInstance.PipeNames[0], PipeDirection.Out))
        {
            await client.ConnectAsync(30_000);
            await client.WriteAsync(message.AsMemory(0, 5));
            singleInstance.Dispose();

            // On Unix, the connection can be accepted while the instance is disposed. It is closed just after, so the end of the message can be sent.
            var stopwatch = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<IOException>(async () =>
            {
                await client.WriteAsync(message.AsMemory(5));
                while (stopwatch.Elapsed < TimeSpan.FromSeconds(30))
                {
                    await Task.Delay(50);
                    await client.WriteAsync(new byte[] { 1 });
                }
            });
        }

        await Task.Delay(200);
        Assert.False(Volatile.Read(ref raised));
    }

    [Fact]
    public async Task TestSingleInstance_ClientThatSendsNothingIsDisconnected()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid()) { NotificationReadTimeout = TimeSpan.FromMilliseconds(100) };
        Assert.True(singleInstance.StartApplication());

        using var client = new NamedPipeClientStream(".", singleInstance.PipeNames[0], PipeDirection.Out);
        await client.ConnectAsync(30_000);

        // The only way for the client to know is to write
        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<IOException>(async () =>
        {
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(500);
                await client.WriteAsync(new byte[] { 1 });
            }
        });
    }

    [Fact]
    public async Task TestSingleInstance_NotifyFirstInstanceReturnsFalseWhenTheMessageIsNotRead()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid()) { ClientConnectionTimeout = TimeSpan.FromMilliseconds(500) };

        // Accepts the connection, and never reads
        using var server = new NamedPipeServerStream(singleInstance.PipeNames[0], PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connection = server.WaitForConnectionAsync();

        var notification = Task.Run(() => singleInstance.NotifyFirstInstance([new string('a', 10_000_000)]));
        Assert.False(await notification.WaitAsync(TimeSpan.FromSeconds(30)));
        await connection.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task TestSingleInstance_LargeMessage()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid()) { ClientConnectionTimeout = TimeSpan.FromSeconds(30) };
        var received = new TaskCompletionSource<SingleInstanceEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        singleInstance.NewInstance += (sender, e) => received.TrySetResult(e);
        Assert.True(singleInstance.StartApplication());

        string[] args = ["", "\u00e9", new string('a', 1_000_000)];
        Assert.True(singleInstance.NotifyFirstInstance(args));
        var eventArgs = await received.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(args, eventArgs.Arguments);
    }

    [Fact]
    public async Task TestSingleInstance_NotifyFirstInstanceReturnsFalseWhenThereAreTooManyArguments()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid()) { ClientConnectionTimeout = TimeSpan.FromSeconds(30) };
        var received = new TaskCompletionSource<SingleInstanceEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        singleInstance.NewInstance += (sender, e) => received.TrySetResult(e);
        Assert.True(singleInstance.StartApplication());

        var args = Enumerable.Repeat("a", 65_537).ToArray();
        Assert.False(singleInstance.NotifyFirstInstance(args));

        // The maximum is received
        Assert.True(singleInstance.NotifyFirstInstance(args[1..]));
        var eventArgs = await received.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(args[1..], eventArgs.Arguments);
    }

    [Fact]
    public async Task TestSingleInstance_StartApplicationFailsWhenTheServerCannotBeCreated()
    {
        var applicationId = Guid.NewGuid();
        using var singleInstance = new SingleInstance(applicationId);
        var received = new TaskCompletionSource<SingleInstanceEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        singleInstance.NewInstance += (sender, e) => received.TrySetResult(e);

        var blockers = singleInstance.PipeNames.Select(BlockPipeName).ToList();
        try
        {
            Assert.Throws<IOException>(() => _ = singleInstance.StartApplication());
            Assert.Throws<IOException>(() => _ = singleInstance.StartApplication());

            // The failed instance does not prevent the others from starting
            using var instanceWithoutServer = new SingleInstance(applicationId) { StartServer = false };
            Assert.True(instanceWithoutServer.StartApplication());
            Assert.False(singleInstance.StartApplication());
        }
        finally
        {
            blockers.ForEach(blocker => blocker.Dispose());
        }

        Assert.True(singleInstance.StartApplication());
        Assert.True(singleInstance.NotifyFirstInstance(["a"]));
        await received.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public void TestSingleInstance_StartApplicationDoesNotJoinThePipeOfAnotherProgram()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid());

        // The pipe accepts other servers, so only the first one can choose its access rights
        using (new NamedPipeServerStream(singleInstance.PipeNames[0], PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
        {
            Assert.Throws<IOException>(() => _ = singleInstance.StartApplication());
        }

        Assert.True(singleInstance.StartApplication());
        Assert.True(singleInstance.NotifyFirstInstance(["a"]));
    }

    [Fact]
    public async Task TestSingleInstance_AnotherInstanceCanStartWhileAClientClosesItsConnection()
    {
        var applicationId = Guid.NewGuid();
        var firstInstance = new SingleInstance(applicationId);
        Assert.True(firstInstance.StartApplication());

        await using var client = new NamedPipeClientStream(".", firstInstance.PipeNames[0], PipeDirection.Out);
        await client.ConnectAsync(30_000);
        await client.WriteAsync(new byte[] { 1 });
        firstInstance.Dispose();

        // On Windows, the pipe exists until the client is closed
        var closeClient = Task.Run(async () =>
        {
            await Task.Delay(100);
            await client.DisposeAsync();
        });

        using var secondInstance = new SingleInstance(applicationId);
        Assert.True(secondInstance.StartApplication());
        Assert.True(secondInstance.NotifyFirstInstance(["a"]));
        await closeClient;
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    [SupportedOSPlatform("windows")]
    public void TestSingleInstance_StartApplicationDoesNotChangeTheExceptionsOfTheMutex()
    {
        var applicationId = Guid.NewGuid();
        using var singleInstance = new SingleInstance(applicationId);

        // The name is the one of another kind of object
        using (new Semaphore(initialCount: 1, maximumCount: 1, @"Local\Mutex" + applicationId.ToString()))
        {
            Assert.Throws<WaitHandleCannotBeOpenedException>(() => _ = singleInstance.StartApplication());
        }

        Assert.True(singleInstance.StartApplication());
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task TestSingleInstance_UsesTheNextFolderWhenTheSocketCannotBeCreated()
    {
        var applicationId = Guid.NewGuid();
        using var singleInstance = new SingleInstance(applicationId);
        var received = new TaskCompletionSource<SingleInstanceEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        singleInstance.NewInstance += (sender, e) => received.TrySetResult(e);

        Assert.True(singleInstance.PipeNames.Count > 1);
        var blockers = singleInstance.PipeNames.SkipLast(1).Select(BlockPipeName).ToList();
        try
        {
            Assert.True(singleInstance.StartApplication());
            Assert.True(File.Exists(singleInstance.PipeNames[^1]));

            using var secondInstance = new SingleInstance(applicationId);
            Assert.False(secondInstance.StartApplication());
            Assert.True(secondInstance.NotifyFirstInstance(["a"]));
            await received.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            blockers.ForEach(blocker => blocker.Dispose());
        }
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task TestSingleInstance_NotifiesAFirstInstanceThatUsesAPreviousVersion()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid());

        // The previous versions give the name of the file to .NET, which adds the temporary folder and the prefix
        var pipeName = Path.GetFileName(singleInstance.PipeNames[0]);
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connection = server.WaitForConnectionAsync();

        Assert.True(singleInstance.NotifyFirstInstance(["a"]));
        await connection.WaitAsync(TimeSpan.FromSeconds(30));
        using var message = new MemoryStream();
        await server.CopyToAsync(message);
        message.Position = 0;
        Assert.Equal(["a"], NotificationMessage.Read(message)?.Arguments);
    }

    [Fact]
    public async Task TestSingleInstance_CompleteMessageIsReceivedWhenTheClientStaysConnected()
    {
        using var singleInstance = new SingleInstance(Guid.NewGuid()) { NotificationReadTimeout = TimeSpan.FromMilliseconds(500) };
        var received = new TaskCompletionSource<SingleInstanceEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        singleInstance.NewInstance += (sender, e) => received.TrySetResult(e);
        Assert.True(singleInstance.StartApplication());

        using var client = new NamedPipeClientStream(".", singleInstance.PipeNames[0], PipeDirection.Out);
        await client.ConnectAsync(30_000);
        await client.WriteAsync(NotificationMessage.Create(processId: 42, ["a"]));

        var eventArgs = await received.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(["a"], eventArgs.Arguments);
    }

    [Fact]
    public async Task TestSingleInstance_ConcurrentDisposeReturnsOnceAnotherInstanceCanStart()
    {
        var applicationId = Guid.NewGuid();
        for (var i = 0; i < 100; i++)
        {
            using var firstInstance = new SingleInstance(applicationId);
            Assert.True(firstInstance.StartApplication());

            var otherDispose = Task.Run(firstInstance.Dispose);
            firstInstance.Dispose();

            using var secondInstance = new SingleInstance(applicationId);
            Assert.True(secondInstance.StartApplication());
            await otherDispose;
        }
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [UnsupportedOSPlatform("windows")]
    public void UnixSocketPath_PrefersThePrivateFolders()
    {
        const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        using var root = new TemporaryFolder(CreateShortTemporaryPath());
        var runtime = Path.Combine(root.FullPath, "run");
        var home = Path.Combine(root.FullPath, "home");
        var temp = Path.Combine(root.FullPath, "tmp");

        var runtimeFolder = Path.Combine(runtime, "single-instance");
        var homeFolder = Path.Combine(home, ".local", "state", "single-instance");
        var runtimePath = Path.Combine(runtimeFolder, "app");
        var homePath = Path.Combine(homeFolder, "app");
        var tempPath = Path.Combine(temp, "CoreFxPipe_app");

        Assert.Equal([runtimePath, homePath, tempPath], UnixSocketPath.GetCandidates("app", runtime, home, temp));
        Assert.Equal(PrivateMode, File.GetUnixFileMode(runtimeFolder));
        Assert.Equal(PrivateMode, File.GetUnixFileMode(homeFolder));

        // The mode of an existing folder is restored
        File.SetUnixFileMode(homeFolder, PrivateMode | UnixFileMode.OtherWrite);
        Assert.Equal([homePath, tempPath], UnixSocketPath.GetCandidates("app", runtimeFolder: null, home, temp));
        Assert.Equal(PrivateMode, File.GetUnixFileMode(homeFolder));

        // The XDG specification says that a relative path is invalid
        Assert.Equal([homePath, tempPath], UnixSocketPath.GetCandidates("app", "relative", home, temp));
        Assert.Equal([tempPath], UnixSocketPath.GetCandidates("app", "", "", temp));
    }

    [Fact]
    [RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [UnsupportedOSPlatform("windows")]
    public void UnixSocketPath_SkipsTheFoldersThatAreNotUsable()
    {
        using var root = new TemporaryFolder(CreateShortTemporaryPath());
        var temp = Path.Combine(root.FullPath, "tmp");

        // Nothing can be created in a file
        var file = Path.Combine(root.FullPath, "file");
        File.WriteAllText(file, "");
        Assert.Equal([Path.Combine(temp, "CoreFxPipe_app")], UnixSocketPath.GetCandidates("app", file, file, temp));

        // The path of a socket has a maximum length
        var longFolder = Path.Combine(root.FullPath, new string('a', 100));
        Assert.Equal([Path.Combine(temp, "CoreFxPipe_app")], UnixSocketPath.GetCandidates("app", longFolder, longFolder, temp));
        Assert.Empty(UnixSocketPath.GetCandidates("app", longFolder, longFolder, longFolder));
    }

    /// <summary>Prevents a server from using the name.</summary>
    private static IDisposable BlockPipeName(string pipeName)
    {
        // A pipe that accepts a single server
        if (OperatingSystem.IsWindows())
            return new NamedPipeServerStream(pipeName, PipeDirection.In, maxNumberOfServerInstances: 1);

        // .NET deletes the file that is at the path of the socket, but cannot delete a folder
        return new TemporaryFolder(pipeName);
    }

    // The path of the temporary folder is already long on macOS
    private static string CreateShortTemporaryPath() => "/tmp/" + Path.GetRandomFileName();

    private static bool RunOnNewThread(Func<bool> action)
    {
        var result = false;
        var thread = new Thread(() => result = action());
        thread.Start();
        thread.Join();
        return Volatile.Read(ref result);
    }

    private static async Task SendRawMessageAsync(string pipeName, byte[] payload)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
        await client.ConnectAsync(30_000);
        if (payload.Length > 0)
        {
            await client.WriteAsync(payload);
            await client.FlushAsync();
        }
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public TemporaryFolder(string path) => FullPath = Directory.CreateDirectory(path).FullName;

        public string FullPath { get; }

        public void Dispose() => Directory.Delete(FullPath, recursive: true);
    }
}
