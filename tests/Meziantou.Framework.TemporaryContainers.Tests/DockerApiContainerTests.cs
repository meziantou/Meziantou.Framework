using Meziantou.Xunit;

namespace Meziantou.Framework.TemporaryContainers.Tests;

// Each test starts its own container. Running them all at once saturates the CI agents and makes the container
// runtimes fail transiently (image pull races, port collisions), so this class does not run in parallel.
[TestClass(DisableParallelization = true)]
public sealed class DockerApiContainerTests() : ContainerRuntimeTestsBase(ContainerRuntime.DockerApi)
{
    // The Linux CI agents ship the Docker daemon, so a socket that does not answer there means the CI setup regressed. Skipping would hide it.
    // The Windows agents are left out on purpose: their Docker Engine is flaky enough that requiring it would fail runs for reasons unrelated to the change under test.
    protected override bool IsRuntimeRequired => OperatingSystem.IsLinux() && TestEnvironment.IsOnGitHubActions();

    [Fact]
    public async Task ExecAsync_SendsTheStandardInputToATerminal()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The daemon can run Windows containers.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        foreach (var (command, input, expected) in new[] { ("head -n1", "abc\n", "abc\r\nabc\r\n"), ("cat", "abc\n", "abc\r\nabc\r\n"), ("cat", "abc", "abcabc") })
        {
            var exec = await container.ExecAsync(options =>
            {
                options.Command.AddRange(command.Split(' '));
                options.Tty = true;
                options.StandardInput = InputSource.FromText(input);
            }, XunitCancellationToken).WaitAsync(TimeSpan.FromSeconds(60), XunitCancellationToken);

            Assert.Equal(expected, exec.StandardOutput);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecAsync_ReportsAFailureOfTheStandardInput(bool isIOException)
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The daemon can run Windows containers.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        var pipe = new System.IO.Pipelines.Pipe();
        Exception failure = isIOException ? new IOException("broken source") : new InvalidDataException("broken source");
        await pipe.Writer.CompleteAsync(failure);
        var exception = await Assert.ThrowsAsync(failure.GetType(), () => container.ExecAsync(options =>
        {
            options.Command.Add("cat");
            options.StandardInput = InputSource.FromStream(pipe.Reader.AsStream());
        }, XunitCancellationToken).WaitAsync(TimeSpan.FromSeconds(60), XunitCancellationToken));
        Assert.Equal("broken source", exception.Message);
    }

    [Fact]
    public async Task GetLogsAsync_ReadsTheLogsOfATerminal()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The daemon can run Windows containers.");

        var definition = CreateHttpServerDefinition();
        definition.Command.Clear();
        definition.Command.AddRange(["sh", "-c", "head -c 40000 /dev/zero | tr '\\0' x; echo; echo SERVER READY; exec httpd -f -p 8080"]);
        definition.DockerApiCreateRequestCustomizer = request => request["Tty"] = true;
        await using var container = await StartWithRetryAsync(definition);

        var entries = new List<LogEntry>();
        await foreach (var entry in container.GetLogsAsync(new ContainerLogsOptions { Follow = false }, XunitCancellationToken))
            entries.Add(entry);

        Assert.Equal(new string('x', 40_000), entries[0].Message);
        Assert.Equal("SERVER READY", entries[1].Message);
        Assert.All(entries, entry => Assert.Equal(LogStream.Stdout, entry.Stream));
    }

    [Fact]
    public Task PauseAndUnpause() => AssertPauseUnpauseAsync();

    [Fact]
    public Task WaitForHealthcheck_WaitsUntilTheContainerIsHealthy() => AssertWaitForHealthcheckAsync();

    [Fact]
    public Task StartAsync_ContainerExitsBeforeTheReadyMessage_ReportsWhatTheContainerPrinted() => AssertStartFailureReportsContainerOutputAsync();

    [Fact]
    public Task Volume_IsCreatedWithTheContainerAndRemovedOnDemand() => AssertVolumeLifecycleAsync();

    [Fact]
    public Task Volume_CarriesItsContentToTheNextContainer() => AssertVolumeSharedBetweenContainersAsync();

    [Fact]
    public Task Volume_ReadOnlyMountRejectsWrites() => AssertReadOnlyVolumeMountAsync();

    [Fact]
    public Task Cleanup_RemovesTheVolumeOfARunThatIsOver() => AssertCleanupRemovesOrphanedVolumeAsync();

    [Fact]
    public Task ExecAsync_RunsAPrivilegedCommand() => AssertPrivilegedExecAsync();

    [Fact]
    public Task WriteFileAsync_WritesAKernelSetting() => AssertWritesAKernelSettingAsync();

    [Fact]
    public Task Cleanup_RemovesTheNetworkOfARunThatIsOver() => AssertCleanupRemovesOrphanedNetworkAsync();

    [Fact]
    public Task Network_ConnectsContainersByAlias() => AssertNetworkConnectsContainersByAliasAsync();

    [Fact]
    public Task CreationOptions_ReachTheContainer() => AssertCreationOptionsReachTheContainerAsync();

    [Fact]
    public Task Reaper_WatchesTheSessionAndStopsWithIt() => AssertReaperLifecycleAsync();

    [Fact]
    public Task Reaper_ReportsWhyItStopped() => AssertReaperReportsWhyItStoppedAsync();

    [Fact]
    public Task Reuse_ResumesAPausedContainer() => AssertReusedPausedContainerIsResumedAsync();

    [Fact]
    public Task EnsureCreatedAsync_RemovesTheBuiltImageWhenTheCreationFails() => AssertFailedCreationRemovesTheBuiltImageAsync();

    [Fact]
    public Task EnsureCreatedAsync_RemovesTheVolumeAndTheNetworkWhoseCreationIsCanceled() => AssertCanceledVolumeAndNetworkAreRemovedAsync();

    [Fact]
    public Task Reaper_RemovesTheSessionWhenTheProcessIsGone() => AssertReaperRemovesTheSessionWhenTheProcessIsGoneAsync();
}
