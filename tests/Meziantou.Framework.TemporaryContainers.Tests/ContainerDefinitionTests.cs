using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Meziantou.Framework.TemporaryContainers.Internals;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.TemporaryContainers.Tests;

public sealed class ContainerDefinitionTests
{
    [Fact]
    public void ImageSource_FromRegistry_CreatesRegistryImage()
    {
        var image = ImageSource.FromRegistry("redis:8");

        var registryImage = Assert.IsType<RegistryImage>(image);
        Assert.Equal("redis:8", registryImage.Name);
    }

    [Fact]
    public void ImageSource_FromDockerfile_CreatesDockerfileImage1()
    {
        var image = ImageSource.FromDockerfile("/tmp/Dockerfile", "/tmp");

        var dockerfileImage = Assert.IsType<DockerfileImage>(image);
        Assert.Equal(Path.GetFullPath("/tmp/Dockerfile"), dockerfileImage.DockerfilePath);
        Assert.Equal(Path.GetFullPath("/tmp"), dockerfileImage.ContextDirectory);
    }

    [Fact]
    public void ImageSource_FromDockerfile_CreatesDockerfileImage2()
    {
        var image = ImageSource.FromDockerfile("/tmp/Dockerfile");

        var dockerfileImage = Assert.IsType<DockerfileImage>(image);
        Assert.Equal(Path.GetFullPath("/tmp/Dockerfile"), dockerfileImage.DockerfilePath);
        Assert.Equal(Path.GetFullPath("/tmp"), dockerfileImage.ContextDirectory);
    }

    [Fact]
    public void ImageSource_FromArchive_CreatesArchiveImage()
    {
        var image = ImageSource.FromArchive("/tmp/image.tar");

        var archiveImage = Assert.IsType<ArchiveImage>(image);
        Assert.Equal(Path.GetFullPath("/tmp/image.tar"), archiveImage.ArchivePath);
    }

    [Fact]
    public void ImageSource_FromExisting_CreatesExistingImage()
    {
        var image = ImageSource.FromExisting("sha256:abcd");

        var existingImage = Assert.IsType<ExistingImage>(image);
        Assert.Equal("sha256:abcd", existingImage.ImageId);
    }

    [Fact]
    public async Task CreateContainer_DeepClonesDefinition()
    {
        var definition = new ContainerDefinition(new RegistryImage("redis:8"));
        definition.Environment.Add("A", "1");
        definition.Ports.Add(6379);

        await using var container = definition.CreateContainer();

        definition.Environment.Add("B", "2");
        definition.Ports.Add(1234);

        Assert.Equal(1, container.Definition.Environment.Count);
        Assert.True(container.Definition.Environment.Contains("A"));
        Assert.False(container.Definition.Environment.Contains("B"));
        Assert.Equal(1, container.Definition.Ports.Count);
    }

    [Fact]
    public async Task CreateContainer_TheDefinitionOfTheContainerCannotBeChanged()
    {
        // The container reads its definition at every step of its life: a reuse identifier set once it runs would make
        // dispose leave the container behind.
        var definition = new ContainerDefinition(new RegistryImage("redis:8"));
        await using var container = definition.CreateContainer();

        Assert.True(container.Definition.IsReadOnly);
        Assert.False(definition.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => container.Definition.ReuseId = "reuse");
        Assert.Throws<InvalidOperationException>(() => container.Definition.Environment.Add("A", "1"));
        Assert.Throws<InvalidOperationException>(() => container.Definition.Ports.Add(80));
        Assert.Throws<InvalidOperationException>(() => container.Definition.Mounts.AddTmpfs("/tmp"));
        Assert.Throws<InvalidOperationException>(() => container.Definition.WaitStrategies.Add(Wait.ForPort(80)));
        Assert.Throws<InvalidOperationException>(() => container.Definition.Logging.Logger = null);
        Assert.Throws<InvalidOperationException>(() => container.Definition.Resources.MemoryLimit = 1);
        Assert.Throws<InvalidOperationException>(() => container.Definition.Network.Alias = "alias");
        Assert.Throws<InvalidOperationException>(() => container.Definition.Command.Clear());
        Assert.Throws<InvalidOperationException>(() => container.Definition.Network.Add("network"));
        Assert.Throws<InvalidOperationException>(() => container.Definition.CapAdd.Add("NET_ADMIN"));
        Assert.Throws<InvalidOperationException>(() => container.Definition.ExtraHosts.Add(ContainerExtraHost.ForHostGateway()));
        Assert.Throws<InvalidOperationException>(() => container.Definition.ExposedPorts.Clear());
        Assert.Throws<InvalidOperationException>(() => container.Definition.AdditionalCreateArguments.Add("--init"));
        Assert.Throws<InvalidOperationException>(() => container.Definition.Resources.Ulimits.Add(new ContainerUlimit("nofile", 1)));
        Assert.Throws<InvalidOperationException>(() => container.Definition.Resources.SharedMemorySize = 1);
        Assert.Throws<InvalidOperationException>(() => container.Definition.Privileged = true);
        Assert.Throws<InvalidOperationException>(() => container.Definition.Healthcheck = ContainerHealthcheck.Disabled);
        Assert.Throws<InvalidOperationException>(() => container.Definition.StopTimeout = TimeSpan.Zero);
        Assert.Throws<InvalidOperationException>(() => container.Definition.StopSignal = "SIGINT");
        Assert.Throws<InvalidOperationException>(() => container.Definition.DockerApiCreateRequestCustomizer = null);

        // A copy of it is a new definition, which can be changed.
        var copy = new ContainerDefinition(container.Definition) { ReuseId = "reuse" };
        Assert.Equal("reuse", copy.ReuseId);
    }

    [Fact]
    public async Task CreateContainer_NamesTheContainerWhenNothingElseDoes()
    {
        await using var unnamed = new ContainerDefinition(new RegistryImage("redis:8")).CreateContainer();
        await using var named = new ContainerDefinition(new RegistryImage("redis:8")) { Name = "mine" }.CreateContainer();
        await using var reused = new ContainerDefinition(new RegistryImage("redis:8")) { ReuseId = "reuse" }.CreateContainer();

        Assert.StartsWith(ResourceNaming.Prefix, unnamed.Definition.Name);
        Assert.Equal("mine", named.Definition.Name);
        Assert.Null(reused.Definition.Name);

        // The generated name belongs to that container: a copy of its definition creates a container of its own.
        Assert.Null(new ContainerDefinition(unnamed.Definition).Name);
        Assert.Equal("mine", new ContainerDefinition(named.Definition).Name);
    }

    [Fact]
    public void CopyConstructor_IsolatesCollectionsFromOriginal()
    {
        var original = new ContainerDefinition(new RegistryImage("redis:8"));
        original.Labels.Add("a", "1");

        var copy = new ContainerDefinition(original);
        original.Labels.Add("b", "2");

        Assert.True(copy.Labels.Contains("a"));
        Assert.False(copy.Labels.Contains("b"));
    }

    [Fact]
    public void CopyConstructor_CopiesTheCreationOptions()
    {
        Action<System.Text.Json.Nodes.JsonObject> customizer = _ => { };
        var healthcheck = new ContainerHealthcheck("true");
        var original = new ContainerDefinition(new RegistryImage("redis:8"))
        {
            Privileged = true,
            Healthcheck = healthcheck,
            StopTimeout = TimeSpan.FromSeconds(3),
            StopSignal = "SIGINT",
            DockerApiCreateRequestCustomizer = customizer,
        };
        original.CapAdd.Add("NET_ADMIN");
        original.CapDrop.Add("ALL");
        original.ExtraHosts.Add(ContainerExtraHost.ForHostGateway());
        original.ExposedPorts.Add(new ContainerExposedPort(80));
        original.AdditionalCreateArguments.Add("--init");
        original.Resources.SharedMemorySize = 1024;
        original.Resources.Ulimits.Add(new ContainerUlimit("nofile", 1));
        original.Network.Add("network", "alias");

        var copy = new ContainerDefinition(original);
        original.CapAdd.Add("SYS_ADMIN");
        original.Resources.Ulimits.Clear();
        original.Network.Add("other");

        Assert.True(copy.Privileged);
        Assert.Same(healthcheck, copy.Healthcheck);
        Assert.Equal(TimeSpan.FromSeconds(3), copy.StopTimeout);
        Assert.Equal("SIGINT", copy.StopSignal);
        Assert.Same(customizer, copy.DockerApiCreateRequestCustomizer);
        Assert.Equal(["NET_ADMIN"], copy.CapAdd);
        Assert.Equal(["ALL"], copy.CapDrop);
        Assert.Equal([ContainerExtraHost.ForHostGateway()], copy.ExtraHosts);
        Assert.Equal([new ContainerExposedPort(80)], copy.ExposedPorts);
        Assert.Equal(["--init"], copy.AdditionalCreateArguments);
        Assert.Equal(1024, copy.Resources.SharedMemorySize);
        Assert.Equal([new ContainerUlimit("nofile", 1)], copy.Resources.Ulimits);
        var attachment = Assert.Single(copy.Network.Attachments);
        Assert.Equal("network", attachment.Network);
        Assert.Equal(["alias"], attachment.Aliases);
    }

    [Fact]
    public void ConfigurationHash_TracksTheCreationOptionsAndKeepsTheHashOfTheDefinitionsThatDoNotUseThem()
    {
        var baseline = new ContainerDefinition(new RegistryImage("redis:8"));
        var hash = ContainerConfigurationHash.Compute(baseline);

        static string ComputeWith(Action<ContainerDefinition> configure)
        {
            var definition = new ContainerDefinition(new RegistryImage("redis:8"));
            configure(definition);
            return ContainerConfigurationHash.Compute(definition);
        }

        string[] hashes =
        [
            ComputeWith(d => d.Privileged = true),
            ComputeWith(d => d.CapAdd.Add("NET_ADMIN")),
            ComputeWith(d => d.CapDrop.Add("NET_ADMIN")),
            ComputeWith(d => d.ExtraHosts.Add(ContainerExtraHost.ForHostGateway())),
            ComputeWith(d => d.ExposedPorts.Add(new ContainerExposedPort(80))),
            ComputeWith(d => d.Healthcheck = ContainerHealthcheck.Disabled),
            ComputeWith(d => d.Healthcheck = new ContainerHealthcheck("true") { Retries = 2 }),
            ComputeWith(d => d.StopTimeout = TimeSpan.FromSeconds(1)),
            ComputeWith(d => d.StopSignal = "SIGINT"),
            ComputeWith(d => d.AdditionalCreateArguments.Add("--init")),
            ComputeWith(d => d.Resources.SharedMemorySize = 1024),
            ComputeWith(d => d.Resources.Ulimits.Add(new ContainerUlimit("nofile", 1))),
            ComputeWith(d => d.Network.Add("network")),
            ComputeWith(d => d.Mounts.AddTmpfs("/tmp", size: 1024)),
            ComputeWith(d => d.Ports.Add(new ContainerPort(53) { Protocol = ContainerPortProtocol.Udp })),
        ];

        Assert.DoesNotContain(hash, hashes);
        Assert.HasCount(hashes.Length, hashes.Distinct(StringComparer.Ordinal));
        Assert.Equal(hash, ComputeWith(d => d.DockerApiCreateRequestCustomizer = _ => { }));
        Assert.Equal(ComputeWith(d => d.Mounts.AddTmpfs("/tmp")), ComputeWith(d => d.Mounts.AddTmpfs("/tmp", size: null)));
    }

    [Fact]
    public void ContainerHealthcheck_ValidatesItsValues()
    {
        Assert.Throws<ArgumentException>(() => new ContainerHealthcheck(" "));
        Assert.Throws<ArgumentException>(() => new ContainerHealthcheck(Array.Empty<string>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContainerHealthcheck("true") { Interval = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContainerHealthcheck("true") { Retries = -1 });
        Assert.True(ContainerHealthcheck.Disabled.IsDisabled);
        Assert.False(new ContainerHealthcheck("true").IsDisabled);
    }

    [Fact]
    public void CopyConstructor_CopiesScalarProperties()
    {
        var original = new ContainerDefinition(new RegistryImage("redis:8"))
        {
            Runtime = ContainerRuntime.Podman,
            PullPolicy = PullPolicy.Always,
            Name = "name",
            ReuseId = "reuse",
            Hostname = "host",
            User = "user",
            WorkingDirectory = "/app",
            StartupTimeout = TimeSpan.FromSeconds(42),
            Platform = "linux/amd64",
        };

        var copy = new ContainerDefinition(original);

        Assert.Equal(ContainerRuntime.Podman, copy.Runtime);
        Assert.Equal(PullPolicy.Always, copy.PullPolicy);
        Assert.Equal("name", copy.Name);
        Assert.Equal("reuse", copy.ReuseId);
        Assert.Equal("host", copy.Hostname);
        Assert.Equal("user", copy.User);
        Assert.Equal("/app", copy.WorkingDirectory);
        Assert.Equal(TimeSpan.FromSeconds(42), copy.StartupTimeout);
        Assert.Equal("linux/amd64", copy.Platform);
    }

    [Fact]
    public void ConfigurationHash_DependsOnThePlatform()
    {
        var definition = new ContainerDefinition(ImageSource.FromRegistry("redis:8"));
        var withPlatform = new ContainerDefinition(definition) { Platform = "linux/amd64" };

        Assert.NotEqual(ContainerConfigurationHash.Compute(definition), ContainerConfigurationHash.Compute(withPlatform));
    }

    [Fact]
    public void ConfigurationHash_DependsOnTheBuildOptionsThatChangeTheImage()
    {
        var dockerfile = ImageSource.FromDockerfile("/src/Dockerfile", "/src");
        var defaultOptions = ImageSource.FromDockerfile("/src/Dockerfile", "/src", new DockerfileBuildOptions());
        var cacheOptions = ImageSource.FromDockerfile("/src/Dockerfile", "/src", new DockerfileBuildOptions { NoCache = true, Pull = true });
        var targetOptions = ImageSource.FromDockerfile("/src/Dockerfile", "/src", new DockerfileBuildOptions { Target = "test" });
        var argumentOptions = new DockerfileBuildOptions();
        argumentOptions.BuildArguments.Add("VERSION", "1");

        var hash = Hash(dockerfile);
        Assert.Equal(hash, Hash(defaultOptions));
        Assert.Equal(hash, Hash(cacheOptions));
        Assert.NotEqual(hash, Hash(targetOptions));
        Assert.NotEqual(hash, Hash(ImageSource.FromDockerfile("/src/Dockerfile", "/src", argumentOptions)));

        static string Hash(ImageSource image) => ContainerConfigurationHash.Compute(new ContainerDefinition(image));
    }

    [Fact]
    public void ImageSource_FromDockerfile_CopiesTheBuildOptions()
    {
        var options = new DockerfileBuildOptions { Target = "test" };
        options.BuildArguments.Add("VERSION", "1");

        var image = Assert.IsType<DockerfileImage>(ImageSource.FromDockerfile("Dockerfile", ".", options));
        options.Target = "other";
        options.BuildArguments.Add("OTHER", "2");

        Assert.Equal("test", image.Settings.Target);
        Assert.Equal([new KeyValuePair<string, string>("VERSION", "1")], image.Settings.BuildArguments);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void ContainerPort_RejectsAPortOutOfRange(int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContainerPort(port));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContainerPort(port, 80));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContainerPort(80) with { Port = port });
    }

    [Fact]
    public void ContainerPort_IsPublishedOnTheLoopbackAddressByDefault()
    {
        Assert.Equal("127.0.0.1", new ContainerPort(80).HostIp);
        Assert.Equal("0.0.0.0", (new ContainerPort(80) with { HostIp = "0.0.0.0" }).HostIp);
        Assert.Throws<ArgumentException>(() => new ContainerPort(80) with { HostIp = "localhost" });
    }

    [Fact]
    public void Ports_RejectsAContainerPortPublishedTwice()
    {
        // The runtimes disagree on what a port published twice means, and GetMappedPort can only report one host port.
        var definition = new ContainerDefinition(new RegistryImage("redis:8"));
        definition.Ports.Add(8080, 80);

        Assert.Throws<ArgumentException>(() => definition.Ports.Add(80));
        Assert.True(definition.Ports.Remove(80));
        definition.Ports.Add(80);
        Assert.Equal(1, definition.Ports.Count);
    }

    [Fact]
    public async Task StartAsync_ForwardsContainerLogsToLogger()
    {
        var runtime = new InMemoryRuntime();
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);

        runtime.Emit(LogStream.Stdout, "hello from stdout");
        runtime.Emit(LogStream.Stderr, "hello from stderr");

        await logger.WaitForMessageAsync("hello from stdout");
        await logger.WaitForMessageAsync("hello from stderr");
    }

    [Fact]
    public async Task EnsureCreatedAsync_WithRunningReusableContainer_ForwardsContainerLogsToLogger()
    {
        var runtime = new InMemoryRuntime
        {
            State = ContainerState.Running,
        };
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
            ReuseId = "reuse",
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.EnsureCreatedAsync(XunitCancellationToken);

        runtime.Emit(LogStream.Stdout, "attached");
        await logger.WaitForMessageAsync("attached");
    }

    [Fact]
    public async Task StopAsync_StopsForwardingContainerLogs()
    {
        var runtime = new InMemoryRuntime();
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);

        runtime.Emit(LogStream.Stdout, "before-stop");
        await logger.WaitForMessageAsync("before-stop");

        await container.StopAsync(XunitCancellationToken);

        runtime.Emit(LogStream.Stdout, "after-stop");
        Assert.Equal(1, runtime.LogAttachCount);
        Assert.DoesNotContain(logger.Messages, message => string.Equals(message, "after-stop", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartAsync_ReattachesWhenTheLogStreamEndsWhileTheContainerIsRunning()
    {
        var runtime = new InMemoryRuntime();
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);

        runtime.Emit(LogStream.Stdout, "before-the-stream-ended");
        await logger.WaitForMessageAsync("before-the-stream-ended");

        // The runtimes end the log stream on their own while the container is running. Stopping there leaves the
        // container silent for the rest of its life.
        runtime.EndLogStream();
        runtime.Emit(LogStream.Stdout, "after-the-stream-ended");
        await logger.WaitForMessageAsync("after-the-stream-ended");

        // Attaching replays the log from the beginning, so what was already forwarded must not be logged twice.
        Assert.Equal(1, logger.Messages.Count(message => string.Equals(message, "before-the-stream-ended", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task StartAsync_StopsForwardingWhenTheLogStreamEndsAndTheContainerIsNoLongerRunning()
    {
        var runtime = new InMemoryRuntime();
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);

        runtime.Emit(LogStream.Stdout, "before-the-container-exited");
        await logger.WaitForMessageAsync("before-the-container-exited");

        runtime.State = ContainerState.Exited;
        runtime.EndLogStream();
        await runtime.WaitForInspectionAsync();

        runtime.Emit(LogStream.Stdout, "after-the-container-exited");
        Assert.Equal(1, runtime.LogAttachCount);
        Assert.DoesNotContain(logger.Messages, message => string.Equals(message, "after-the-container-exited", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartAsync_ForwardsTheLogsOfAContainerThatExitedAndIsStartedAgain()
    {
        // The pump of the first run ends with the container. The second run must get a pump of its own.
        var runtime = new InMemoryRuntime();
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "first run");
        await logger.WaitForMessageAsync("first run");

        runtime.State = ContainerState.Exited;
        runtime.EndLogStream();
        await runtime.WaitForInspectionAsync();

        await container.StartAsync(XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "second run");
        await logger.WaitForMessageAsync("second run");
    }

    [Fact]
    public async Task RestartAsync_DoesNotForwardTheLogsOfTheEarlierRunAgain()
    {
        var runtime = new InMemoryRuntime();
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "before-restart");
        await logger.WaitForMessageAsync("before-restart");

        await container.RestartAsync(XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "after-restart");
        await logger.WaitForMessageAsync("after-restart");

        Assert.Equal(1, logger.Messages.Count(message => string.Equals(message, "before-restart", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_TheWaitDoesNotMatchTheLogsOfAnEarlierRun(bool logsIncludeTimestamps)
    {
        // A container started again keeps the logs of its earlier run. The ready message of that run must not report
        // the new run as ready, whether the runtime time-stamps its entries or not.
        var runtime = new InMemoryRuntime { LogsHaveTimestamps = logsIncludeTimestamps };
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
            StartupTimeout = TimeSpan.FromMinutes(5),
        };
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));

        await using var container = definition.CreateContainer();
        runtime.OnStart = () => runtime.Emit(LogStream.Stdout, "SERVER READY");
        await container.StartAsync(XunitCancellationToken);
        await container.StopAsync(XunitCancellationToken);

        runtime.OnStart = null;
        var attachCount = runtime.LogAttachCount;
        var start = container.StartAsync(XunitCancellationToken);
        await runtime.WaitForLogAttachAsync(attachCount);

        // The wait is attached and has been replayed every entry: a match on the earlier run would complete it at once.
        Assert.NotSame(start, await Task.WhenAny(start, Task.Delay(TimeSpan.FromMilliseconds(200), XunitCancellationToken)));

        runtime.Emit(LogStream.Stdout, "SERVER READY");
        await start;
    }

    [Fact]
    public async Task StartAsync_TheWaitFindsTheReadyMessageWhenTheLogsOfTheEarlierRunAreRotated()
    {
        // A log driver that rotates the log while the new run starts removes entries of the earlier run: skipping as
        // many entries as the earlier run wrote would skip the ready message of the new one.
        var runtime = new InMemoryRuntime { LogsHaveTimestamps = true };
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
            StartupTimeout = TimeSpan.FromMinutes(5),
        };
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));

        await using var container = definition.CreateContainer();
        runtime.OnStart = () =>
        {
            runtime.Emit(LogStream.Stdout, "starting");
            runtime.Emit(LogStream.Stdout, "SERVER READY");
        };
        await container.StartAsync(XunitCancellationToken);
        await container.StopAsync(XunitCancellationToken);

        runtime.OnStart = () =>
        {
            runtime.RotateLogs();
            runtime.Emit(LogStream.Stdout, "SERVER READY");
        };
        await container.StartAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task RestartAsync_ForwardsTheNewRunWhenTheLogsOfTheEarlierRunAreRotated()
    {
        var runtime = new InMemoryRuntime { LogsHaveTimestamps = true };
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "before-restart");
        await logger.WaitForMessageAsync("before-restart");

        runtime.OnStart = () =>
        {
            runtime.RotateLogs();
            runtime.Emit(LogStream.Stdout, "after-restart");
        };
        await container.RestartAsync(XunitCancellationToken);
        await logger.WaitForMessageAsync("after-restart");

        Assert.Equal(1, logger.Messages.Count(message => string.Equals(message, "before-restart", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_TheWaitDoesNotMatchTheLogsOfAnEarlierRunOfAnAdoptedContainer(bool logsIncludeTimestamps)
    {
        // Another process created the reused container, ran it and stopped it: its logs are all from an earlier run.
        var runtime = new InMemoryRuntime { LogsHaveTimestamps = logsIncludeTimestamps, State = ContainerState.Exited };
        runtime.Emit(LogStream.Stdout, "SERVER READY");
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
            ReuseId = "reuse",
            StartupTimeout = TimeSpan.FromMinutes(5),
        };
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));

        await using var container = definition.CreateContainer();
        var start = container.StartAsync(XunitCancellationToken);
        await runtime.WaitForLogAttachAsync(0);

        Assert.NotSame(start, await Task.WhenAny(start, Task.Delay(TimeSpan.FromMilliseconds(200), XunitCancellationToken)));

        runtime.Emit(LogStream.Stdout, "SERVER READY");
        await start;
    }

    [Fact]
    public async Task StartAsync_ReattachingTheLogPumpResumesAtTheLastForwardedEntry()
    {
        var runtime = new InMemoryRuntime { LogsHaveTimestamps = true };
        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
        };
        definition.Logging.Logger = logger;

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "before-the-stream-ended");
        await logger.WaitForMessageAsync("before-the-stream-ended");

        runtime.EndLogStream();
        await runtime.WaitForLogAttachAsync(1);
        runtime.Emit(LogStream.Stdout, "after-the-stream-ended");
        await logger.WaitForMessageAsync("after-the-stream-ended");

        // The runtime is asked for the entries from the last one forwarded, rather than for the whole log.
        var reattach = runtime.LogRequests.Where(options => options.Follow).ElementAt(1);
        Assert.NotNull(reattach.Since);
        Assert.Equal(1, logger.Messages.Count(message => string.Equals(message, "before-the-stream-ended", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task GetLogsAsync_PassesACopyOfTheOptionsToTheRuntime()
    {
        var runtime = new InMemoryRuntime { LogsHaveTimestamps = true };
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime };

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "first");
        runtime.Emit(LogStream.Stderr, "error");
        runtime.Emit(LogStream.Stdout, "second");
        runtime.Emit(LogStream.Stdout, "third");

        var options = new ContainerLogsOptions { Follow = false, Tail = 3, IncludeStandardError = false };
        var logs = container.GetLogsAsync(options, XunitCancellationToken);
        options.Tail = null;

        var messages = new List<string>();
        await foreach (var entry in logs)
            messages.Add(entry.Message);

        Assert.Equal(["second", "third"], messages);
    }

    [Fact]
    public async Task GetLogsAsync_RefusesOptionsWithoutAStream()
    {
        var runtime = new InMemoryRuntime();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime };

        await using var container = definition.CreateContainer();
        await container.EnsureCreatedAsync(XunitCancellationToken);

        Assert.Throws<ArgumentException>("options", () => container.GetLogsAsync(new ContainerLogsOptions { IncludeStandardOutput = false, IncludeStandardError = false }, XunitCancellationToken));
    }

    [Fact]
    public async Task DeleteAsync_ALaterStartCreatesANewContainer()
    {
        var runtime = new InMemoryRuntime();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime };

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);
        await container.DeleteAsync(XunitCancellationToken);

        Assert.Throws<InvalidOperationException>(() => container.Id);
        Assert.False(await container.ExistsAsync(XunitCancellationToken));

        await container.StartAsync(XunitCancellationToken);
        Assert.Equal(2, runtime.CreateCount);
    }

    [Fact]
    public async Task EnsureCreatedAsync_DoesNotCreateASecondContainerAfterAFailedInspect()
    {
        var runtime = new InMemoryRuntime { FailNextInspect = true };
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime };

        await using var container = definition.CreateContainer();
        await Assert.ThrowsAsync<InvalidOperationException>(() => container.EnsureCreatedAsync(XunitCancellationToken));
        await container.EnsureCreatedAsync(XunitCancellationToken);

        Assert.Equal(1, runtime.CreateCount);
    }

    [Fact]
    public async Task EnsureCreatedAsync_RemovesAContainerWhoseCreationFailed()
    {
        // The daemon may have created the container before the request failed, and its id is unknown: the name the
        // library gave it is what removes it.
        var runtime = new InMemoryRuntime { FailCreate = true };
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime };

        await using var container = definition.CreateContainer();
        await Assert.ThrowsAsync<InvalidOperationException>(() => container.EnsureCreatedAsync(XunitCancellationToken));

        Assert.Equal([container.Definition.Name], runtime.Deleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnsureCreatedAsync_RemovesAContainerCreatedAfterTheCancellation(bool named)
    {
        using var cts = new CancellationTokenSource();
        var runtime = new InMemoryRuntime { State = ContainerState.Removed };
        runtime.OnCreate = async _ =>
        {
            await cts.CancelAsync();
            await Task.Yield();
        };
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, Name = named ? "my-container" : null };

        await using var container = definition.CreateContainer();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => container.EnsureCreatedAsync(cts.Token));

        Assert.Equal(1, runtime.CreateCount);
        Assert.Equal([container.Definition.Name], runtime.Deleted);
        Assert.Equal(ContainerState.Removed, runtime.State);
    }

    [Fact]
    public async Task EnsureCreatedAsync_KeepsTheContainerOfSomebodyElseThatHasTheSameName()
    {
        var runtime = new InMemoryRuntime { State = ContainerState.Running, ConflictOnCreate = true };
        runtime.Labels[ResourceLabels.Instance] = "another-instance";
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, Name = "my-container" };

        await using (var container = definition.CreateContainer())
            await Assert.ThrowsAsync<ContainerRuntimeException>(() => container.EnsureCreatedAsync(XunitCancellationToken));

        Assert.Empty(runtime.Deleted);
    }

    [Fact]
    public async Task DisposeAsync_RemovesTheContainerThatIsBeingCreated()
    {
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = new InMemoryRuntime
        {
            State = ContainerState.Removed,
            OnCreate = _ =>
            {
                requested.SetResult();
                return answer.Task;
            },
        };
        var container = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime }.CreateContainer();

        var start = container.StartAsync(XunitCancellationToken);
        await requested.Task;
        var dispose = container.DisposeAsync();
        answer.SetResult();

        await dispose;
        await Assert.ThrowsAsync<ObjectDisposedException>(() => start);
        Assert.Equal(ContainerState.Removed, runtime.State);
        Assert.Single(runtime.Deleted);
    }

    [Fact]
    public async Task StartAsync_ConcurrentCallsCreateOneContainer()
    {
        var runtime = new InMemoryRuntime { OnCreate = static _ => Task.Delay(20) };
        await using var container = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime }.CreateContainer();

        await Task.WhenAll(container.StartAsync(XunitCancellationToken), container.StartAsync(XunitCancellationToken), container.EnsureCreatedAsync(XunitCancellationToken));

        Assert.Equal(1, runtime.CreateCount);
        Assert.Empty(runtime.Deleted);
    }

    [Fact]
    public async Task StartAsync_ResumesAPausedContainer()
    {
        var runtime = new InMemoryRuntime { State = ContainerState.Paused };
        await using var container = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, ReuseId = "shared" }.CreateContainer();

        await container.StartAsync(XunitCancellationToken);

        Assert.Equal(1, runtime.UnpauseCount);
        Assert.Equal(ContainerState.Running, runtime.State);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task StartAsync_SkipsTheEarlierRunsOfARunningContainerWhenTheTimesCanBeCompared(bool timesMatch, int expectedCount)
    {
        var runtime = new InMemoryRuntime { LogsHaveTimestamps = true, LogTimesMatch = timesMatch };
        runtime.Emit(LogStream.Stdout, "run 1");
        runtime.FinishedAt = DateTimeOffset.UnixEpoch.AddTicks(1);
        runtime.AdvanceClock();
        await runtime.StartAsync("id", XunitCancellationToken);
        runtime.Emit(LogStream.Stdout, "run 2");

        var logger = new ListLogger();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, ReuseId = "shared" };
        definition.Logging.Logger = logger;
        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);
        await logger.WaitForMessageAsync("run 2");

        Assert.HasCount(expectedCount, logger.Messages);
    }

    [Fact]
    public async Task EnsureCreatedAsync_RefusesAReusedContainerThatUsesResourcesOfTheRun()
    {
        var runtime = new InMemoryRuntime();
        await using var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();
        await using var network = new NetworkDefinition { Runtime = runtime }.CreateNetwork();

        var withVolume = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, ReuseId = "shared" };
        withVolume.Mounts.AddVolume(volume, "/data");
        var withNetwork = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, ReuseId = "shared" };
        withNetwork.Network.Add(network);

        foreach (var definition in new[] { withVolume, withNetwork })
        {
            await using var container = definition.CreateContainer();
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => container.EnsureCreatedAsync(XunitCancellationToken));
            Assert.Contains("ReuseId", exception.Message);
        }

        Assert.Equal(0, runtime.CreateCount);
    }

    [Fact]
    public async Task EnsureCreatedAsync_RefusesAReusedContainerWhoseDockerfileChanged()
    {
        using var directory = TemporaryDirectory.Create();
        var dockerfile = directory.FullPath / "Dockerfile";
        await File.WriteAllTextAsync(dockerfile, "FROM busybox\nCMD echo version 1", XunitCancellationToken);
        var runtime = new InMemoryRuntime();

        await using (var container = Create())
            await container.EnsureCreatedAsync(XunitCancellationToken);

        await using (var container = Create())
            await container.EnsureCreatedAsync(XunitCancellationToken);

        await File.WriteAllTextAsync(dockerfile, "FROM busybox\nCMD echo version 2", XunitCancellationToken);
        await using (var container = Create())
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => container.EnsureCreatedAsync(XunitCancellationToken));
            Assert.Contains("different definition", exception.Message);
        }

        TemporaryContainer Create() => new ContainerDefinition(ImageSource.FromDockerfile(dockerfile, directory.FullPath)) { Runtime = runtime, ReuseId = "shared" }.CreateContainer();
    }

    [Fact]
    public async Task EnsureCreatedAsync_RefusesAReusedContainerCreatedFromAnotherDefinition()
    {
        var runtime = new InMemoryRuntime();
        var original = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, ReuseId = "reuse" };
        original.Environment.Add("MODE", "first");
        await using (var probe = original.CreateContainer())
        {
            runtime.Labels[ResourceLabels.ConfigurationHash] = probe.Definition.ConfigurationHash!;
        }

        var changed = new ContainerDefinition(original);
        changed.Environment.Add("MODE", "second");

        await using var sameContainer = original.CreateContainer();
        await sameContainer.EnsureCreatedAsync(XunitCancellationToken);

        await using var changedContainer = changed.CreateContainer();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => changedContainer.EnsureCreatedAsync(XunitCancellationToken));
        Assert.Contains("different definition", exception.Message);
        Assert.Throws<InvalidOperationException>(() => changedContainer.Id);
    }

    [Fact]
    public async Task EnsureCreatedAsync_UsesTheReusedContainerWhenTheUnusedImageCannotBeDeleted()
    {
        var runtime = new InMemoryRuntime
        {
            FailImageDeletion = true,
            OnCreate = definition =>
            {
                definition.Creation!.BuiltImages.Add("built-by-this-process:1");
                return Task.CompletedTask;
            },
        };
        await using var container = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime, ReuseId = "reuse" }.CreateContainer();

        await container.EnsureCreatedAsync(XunitCancellationToken);

        Assert.Equal("id", container.Id);
        Assert.Equal(["built-by-this-process:1"], runtime.DeletedImages);
    }

    [Fact]
    public async Task EnsureCreatedAsync_ReadsBackTheCredentialsAReusedContainerWasCreatedWith()
    {
        // Every process generates its own password, and the adopted container only knows the one of the process that
        // created it.
        var runtime = new InMemoryRuntime();
        var creator = ContainerDefinition.CreateSqlServer();
        creator.Runtime = runtime;
        creator.ReuseId = "shared-sql";
        await using (var probe = creator.CreateContainer())
        {
            runtime.Labels[ResourceLabels.ConfigurationHash] = probe.Definition.ConfigurationHash!;
        }
        runtime.Environment["MSSQL_SA_PASSWORD"] = creator.SaPassword;
        runtime.Environment["SA_PASSWORD"] = creator.SaPassword;

        var adopter = ContainerDefinition.CreateSqlServer();
        adopter.Runtime = runtime;
        adopter.ReuseId = "shared-sql";
        Assert.NotEqual(creator.SaPassword, adopter.SaPassword);

        await using var container = adopter.CreateContainer();
        await container.EnsureCreatedAsync(XunitCancellationToken);

        Assert.Equal(creator.SaPassword, container.Definition.Environment.GetValue("MSSQL_SA_PASSWORD"));
    }

    [Fact]
    public async Task WaitUntilReadyAsync_ReportsTheTimeoutWithWhatExplainsIt()
    {
        var runtime = new InMemoryRuntime();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test"))
        {
            Runtime = runtime,
            StartupTimeout = TimeSpan.FromMilliseconds(200),
        };
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));

        await using var container = definition.CreateContainer();
        runtime.OnStart = () => runtime.Emit(LogStream.Stderr, "waiting for the configuration");

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => container.StartAsync(XunitCancellationToken));
        Assert.IsAssignableTo<OperationCanceledException>(exception.InnerException);
        Assert.Contains("log message 'SERVER READY'", exception.Message);
        Assert.Contains("Running", exception.Message);
        Assert.Contains("[stderr] waiting for the configuration", exception.Message);
    }

    [Fact]
    public async Task WaitUntilReadyAsync_DoesNotReportTheCancellationOfAStrategyAsTheStartupTimeout()
    {
        var runtime = new InMemoryRuntime();
        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime };
        definition.WaitStrategies.Add(new ThrowingWaitStrategy(new TaskCanceledException("The HTTP client timed out.")));

        await using var container = definition.CreateContainer();

        var exception = await Assert.ThrowsAsync<TaskCanceledException>(() => container.StartAsync(XunitCancellationToken));
        Assert.Equal("The HTTP client timed out.", exception.Message);
    }

    [Fact]
    public void WaitStrategies_DescribeThemselves()
    {
        Assert.Equal("port 8080", Wait.ForPort(8080).ToString());
        Assert.Equal("log message 'READY' (2 occurrence(s))", Wait.ForLogMessage("READY", occurrences: 2).ToString());
        Assert.Equal("command 'pg_isready --host 127.0.0.1'", Wait.ForCommand("pg_isready", "--host", "127.0.0.1").ToString());
        Assert.Equal("HTTPS HEAD /health on port 8443", Wait.ForHttp(8443, "/health", options => { options.UseHttps = true; options.Method = HttpMethod.Head; }).ToString());
        Assert.Equal("healthcheck", Wait.ForHealthcheck().ToString());
        Assert.Equal("any of (healthcheck, port 8080)", Wait.ForAny(Wait.ForHealthcheck(), Wait.ForPort(8080)).ToString());
    }

    private sealed class ThrowingWaitStrategy(Exception exception) : IWaitStrategy
    {
        public Task WaitAsync(TemporaryContainer container, CancellationToken cancellationToken) => Task.FromException(exception);
    }

    private sealed class InMemoryRuntime : ContainerRuntime
    {
        private readonly List<LogEntry> _logs = [];
        private readonly ConcurrentQueue<ContainerLogsOptions> _logRequests = new();
        private int _removedLogCount;
        private int _logStreamGeneration;
        private int _logAttachCount;
        private int _inspectCount;
        private int _inspectCountAtLogStreamEnd;
        private long _clock;

        public InMemoryRuntime()
            : base("InMemory")
        {
        }

        public ContainerState State { get; set; } = ContainerState.Created;

        public bool LogsHaveTimestamps { get; init; }

        public Action? OnStart { get; set; }

        public bool FailNextInspect { get; set; }

        public bool FailCreate { get; set; }

        /// <summary>Mimics a daemon that finishes a creation after its client left: called once the request is sent, before the container exists.</summary>
        public Func<ContainerDefinition, Task>? OnCreate { get; set; }

        /// <summary>Mimics a creation refused because another container has the name.</summary>
        public bool ConflictOnCreate { get; set; }

        /// <summary>Mimics a daemon that refuses to delete an image that is in use.</summary>
        public bool FailImageDeletion { get; init; }

        public List<string> DeletedImages { get; } = [];

        internal override bool SupportsImageCleanup => true;

        public int UnpauseCount { get; private set; }

        public bool LogTimesMatch { get; init; }

        public DateTimeOffset? FinishedAt { get; set; }

        internal override bool LogTimesMatchContainerTimes => LogTimesMatch;

        public int CreateCount { get; private set; }

        public List<string> Deleted { get; } = [];

        public Dictionary<string, string> Labels { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

        private DateTimeOffset? StartedAt { get; set; }

        /// <summary>Gets the options of every request for the logs, in order.</summary>
        public IReadOnlyCollection<ContainerLogsOptions> LogRequests => _logRequests.ToArray();

        /// <summary>Gets the number of times the log stream has been attached to.</summary>
        public int LogAttachCount => Volatile.Read(ref _logAttachCount);

        public override Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        internal override bool LogsIncludeTimestamps => LogsHaveTimestamps;

        internal override Task DeleteImageAsync(string image, CancellationToken cancellationToken)
        {
            DeletedImages.Add(image);
            return FailImageDeletion ? Task.FromException(new ContainerRuntimeException("The image is in use.")) : Task.CompletedTask;
        }

        internal override Task UnpauseAsync(string id, CancellationToken cancellationToken)
        {
            UnpauseCount++;
            State = ContainerState.Running;
            return Task.CompletedTask;
        }

        internal override async Task<string> EnsureCreatedAsync(ContainerDefinition definition, CancellationToken cancellationToken)
        {
            if (FailCreate)
                throw new InvalidOperationException("The daemon did not answer.");

            if (OnCreate is { } onCreate)
            {
                definition.Creation!.IsRequested = true;
                await PendingCreation.RunAsync(async ct =>
                {
                    await onCreate(definition).WaitAsync(ct);
                    return true;
                }, cancellationToken);
            }

            if (ConflictOnCreate)
                throw new ContainerRuntimeException("The container name is already in use.");

            foreach (var (name, value) in ResourceLabels.Build(definition))
                Labels.TryAdd(name, value);

            if (State is ContainerState.Removed)
                State = ContainerState.Created;

            CreateCount++;
            return "id";
        }

        internal override Task StartAsync(string id, CancellationToken cancellationToken)
        {
            // Starting a container that runs changes nothing
            if (State is ContainerState.Running)
                return Task.CompletedTask;

            State = ContainerState.Running;

            // The timestamps of the entries and the start time come from the same clock, and a start happens after every
            // entry written before it.
            StartedAt = NextTimestamp();
            OnStart?.Invoke();
            return Task.CompletedTask;
        }

        internal override Task StopAsync(string id, CancellationToken cancellationToken)
        {
            State = ContainerState.Exited;
            return Task.CompletedTask;
        }

        internal override async Task RestartAsync(string id, CancellationToken cancellationToken)
        {
            await StopAsync(id, cancellationToken);
            await StartAsync(id, cancellationToken);
        }

        internal override Task DeleteAsync(string id, CancellationToken cancellationToken)
        {
            Deleted.Add(id);
            State = ContainerState.Removed;
            return Task.CompletedTask;
        }

        internal override Task<bool> ExistsAsync(string id, CancellationToken cancellationToken) => Task.FromResult(State is not ContainerState.Removed);

        internal override Task<ContainerInfo> InspectAsync(string id, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _inspectCount);
            if (FailNextInspect)
            {
                FailNextInspect = false;
                throw new InvalidOperationException("The daemon did not answer.");
            }

            var info = new ContainerInfo
            {
                Id = id,
                Name = "name",
                State = State,
                StartedAt = StartedAt,
                FinishedAt = FinishedAt,
                Labels = Labels,
                Environment = Environment,
            };

            return Task.FromResult(info);
        }

        /// <summary>Waits until the log stream is attached to more than <paramref name="count"/> times.</summary>
        public async Task WaitForLogAttachAsync(int count)
        {
            while (LogAttachCount <= count)
                await Task.Delay(10, XunitCancellationToken);
        }

        /// <summary>Waits until the container is inspected after the last call to <see cref="EndLogStream"/>, which is what the log pump and the wait do once a log stream ends.</summary>
        /// <remarks>The count to exceed is taken by <see cref="EndLogStream"/>: the pump can inspect the container before this method even starts, and it inspects only once when the container is no longer running.</remarks>
        public async Task WaitForInspectionAsync()
        {
            var initial = Volatile.Read(ref _inspectCountAtLogStreamEnd);
            while (Volatile.Read(ref _inspectCount) <= initial)
                await Task.Delay(10, XunitCancellationToken);
        }

        internal override async IAsyncEnumerable<LogEntry> GetLogsAsync(string id, ContainerLogsOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            // Mimics the real runtimes: every attach replays the log from the beginning (or from 'since', inclusive,
            // or from the last 'tail' entries), and the stream can end on its own while the container is still running.
            _logRequests.Enqueue(options);
            if (options.Follow)
                Interlocked.Increment(ref _logAttachCount);

            var generation = Volatile.Read(ref _logStreamGeneration);
            int index;
            lock (_logs)
            {
                index = options.Tail is { } tail ? Math.Max(0, _logs.Count - tail) : 0;
                index += _removedLogCount;
            }

            while (Volatile.Read(ref _logStreamGeneration) == generation)
            {
                LogEntry? entry = null;
                lock (_logs)
                {
                    // An entry the rotation removed while the stream was attached is not sent.
                    index = Math.Max(index, _removedLogCount);
                    if (index - _removedLogCount < _logs.Count)
                    {
                        entry = _logs[index - _removedLogCount];
                        index++;
                    }
                }

                if (entry is not null && (!options.Includes(entry.Stream) || entry.Timestamp < options.Since || entry.Timestamp > options.Until))
                    continue;

                if (entry is null)
                {
                    if (!options.Follow)
                        yield break;

                    await Task.Delay(10, cancellationToken);
                    continue;
                }

                yield return entry;
            }
        }

        internal override IReadOnlyDictionary<int, int> ResolvePortMap(ContainerInfo info, ContainerDefinition definition)
        {
            return new Dictionary<int, int>();
        }

        /// <summary>Removes the oldest entries of the log, as a log driver that rotates or truncates the log does.</summary>
        public void RotateLogs()
        {
            lock (_logs)
            {
                _removedLogCount += _logs.Count;
                _logs.Clear();
            }
        }

        public void AdvanceClock() => _ = NextTimestamp();

        public void Emit(LogStream stream, string message)
        {
            lock (_logs)
            {
                _logs.Add(new LogEntry(stream, message, LogsHaveTimestamps ? NextTimestamp() : null));
            }
        }

        /// <summary>A clock that never gives the same time twice, unlike the system clock, whose resolution can be coarse.</summary>
        private DateTimeOffset NextTimestamp() => DateTimeOffset.UnixEpoch.AddTicks(Interlocked.Increment(ref _clock));

        /// <summary>Ends the current log stream, as the runtimes do while the container is still running.</summary>
        public void EndLogStream()
        {
            Volatile.Write(ref _inspectCountAtLogStreamEnd, Volatile.Read(ref _inspectCount));
            Interlocked.Increment(ref _logStreamGeneration);
        }
    }

    private sealed class ListLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public string[] Messages => _messages.ToArray();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _messages.Enqueue(formatter(state, exception));
        }

        /// <summary>Waits for a message, bounded by the test timeout rather than a budget of its own: a thread pool that is busy with the other tests can delay the pump for a long time.</summary>
        public async Task WaitForMessageAsync(string message)
        {
            while (!_messages.Any(value => string.Equals(value, message, StringComparison.Ordinal)))
                await Task.Delay(20, XunitCancellationToken);
        }
    }

    [Fact]
    public void Documentation_ListsTheDefaultImages()
    {
        using var stream = typeof(ContainerDefinitionTests).Assembly.GetManifestResourceStream("03-Databases.md");
        using var reader = new StreamReader(stream!);
        var documentation = reader.ReadToEnd();
        var xmlDocumentation = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Meziantou.Framework.TemporaryContainers.xml"));

        AssertIsDocumented("CreateRedis", 6379, ContainerDefinition.CreateRedis());
        AssertIsDocumented("CreatePostgreSql", 5432, ContainerDefinition.CreatePostgreSql());
        AssertIsDocumented("CreateMongoDb", 27017, ContainerDefinition.CreateMongoDb());
        AssertIsDocumented("CreateSqlServer", 1433, ContainerDefinition.CreateSqlServer());

        void AssertIsDocumented(string method, int port, ContainerDefinition definition)
        {
            var image = Assert.IsType<RegistryImage>(definition.Image);
            Assert.Contains($"| `ContainerDefinition.{method}()` | `{image.Name}` | {port} |", documentation, StringComparison.Ordinal);
            Assert.Equal(port, Assert.Single(definition.Ports).Port);

            // The compiler generates several members for a method of an extension block, but only one has the text
            var returns = Assert.Single(xmlDocumentation.Descendants("member").Where(member => member.Attribute("name")!.Value.EndsWith("." + method, StringComparison.Ordinal)).Elements("returns"));
            Assert.Equal(image.Name, Assert.Single(returns.Elements("c")).Value);
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
