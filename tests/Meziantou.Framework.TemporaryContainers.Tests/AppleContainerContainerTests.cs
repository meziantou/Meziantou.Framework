using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Tests;

// Each test starts its own container. Running them all at once saturates the CI agents and makes the container
// runtimes fail transiently (image pull races, port collisions), so this class does not run in parallel.
[TestClass(DisableParallelization = true)]
public sealed class AppleContainerContainerTests() : ContainerRuntimeTestsBase(ContainerRuntime.AppleContainer)
{
    [Fact]
    public async Task PauseAsync_IsNotSupported()
    {
        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        await Assert.ThrowsAsync<NotSupportedException>(() => container.PauseAsync(XunitCancellationToken));
    }

    [Fact]
    public Task FailedCommand_ReportsWhatTheRuntimeComplainedAbout() => AssertFailedCommandReportsWhatTheRuntimeComplainedAboutAsync();

    // AssertVolumeSharedBetweenContainersAsync is not run here: apple/container 1.1.0 hangs on any operation against
    // a container that mounts a volume a deleted container used, which takes the whole test host down with it.
    [Fact]
    public Task Volume_IsCreatedWithTheContainerAndRemovedOnDemand() => AssertVolumeLifecycleAsync();

    [Fact]
    public Task Volume_ReadOnlyMountRejectsWrites() => AssertReadOnlyVolumeMountAsync();

    [Fact]
    public Task Cleanup_RemovesTheVolumeOfARunThatIsOver() => AssertCleanupRemovesOrphanedVolumeAsync();

    [Fact]
    public Task Cleanup_RemovesTheNetworkOfARunThatIsOver() => AssertCleanupRemovesOrphanedNetworkAsync();

    [Fact]
    public async Task Network_ConnectsContainersByAlias()
    {
        // Registering a domain changes the DNS configuration of the machine and needs an administrator, so the test only
        // uses one that is already there.
        var domain = await GetDefaultDnsDomainAsync();
        global::Xunit.Assert.SkipWhen(domain is null, "apple/container only resolves the aliases below a DNS domain, and no default domain is configured.");
        global::Xunit.Assert.SkipUnless(File.Exists("/etc/resolver/containerization." + domain), $"The default DNS domain '{domain}' of apple/container is not registered with 'container system dns create'.");

        await AssertNetworkConnectsContainersByAliasAsync();
    }

    [Fact]
    public async Task Network_AnAliasNeedsADnsDomain()
    {
        global::Xunit.Assert.SkipWhen(await GetDefaultDnsDomainAsync() is not null, "A default DNS domain is configured.");

        var definition = CreateHttpServerDefinition();
        definition.Network.Alias = "web";
        await using var container = definition.CreateContainer();

        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => container.StartAsync(XunitCancellationToken));
        Assert.Contains("'web'", exception.Message);
        Assert.Contains("container system dns create", exception.Message);
    }

    [Fact]
    public async Task GetLogsAsync_EndsWhenTheContainerExits()
    {
        await using var container = await StartWithRetryAsync(CreateShellDefinition("echo first; sleep 2; echo last"));

        // Once while the container runs, and once after it exited
        Assert.Equal(["first", "last"], await ReadAsync());
        Assert.Equal(ContainerState.Exited, (await container.InspectAsync(XunitCancellationToken)).State);
        Assert.Equal(["first", "last"], await ReadAsync());

        async Task<List<string>> ReadAsync()
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            var messages = new List<string>();
            await foreach (var entry in container.GetLogsAsync(cts.Token))
                messages.Add(entry.Message);

            return messages;
        }
    }

    [Fact]
    public async Task Files_CopyKeepsThePermissionsOfAFile()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows files have no permissions to keep.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        using var directory = TemporaryDirectory.Create();
        var source = directory.FullPath / "tool";
        await File.WriteAllTextAsync(source, "content", XunitCancellationToken);
        File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // To the path of the file, and to an existing directory
        await container.CopyToContainerAsync(source, "/tmp/copied file", XunitCancellationToken);
        await container.CopyToContainerAsync(source, "/tmp", XunitCancellationToken);
        var exec = await container.ExecAsync(options => options.Command.AddRange(["stat", "-c", "%a", "/tmp/copied file", "/tmp/tool"]), XunitCancellationToken);
        Assert.Equal(["700", "700"], exec.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        await container.CopyFromContainerAsync("/tmp/tool", directory.FullPath / "copy", XunitCancellationToken);
        Directory.CreateDirectory(directory.FullPath / "existing");
        await container.CopyFromContainerAsync("/tmp/tool", directory.FullPath / "existing", XunitCancellationToken);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory.FullPath / "copy"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory.FullPath / "existing" / "tool"));
    }

    private static async Task<string?> GetDefaultDnsDomainAsync()
    {
        var runtime = (AppleContainerRuntime)ContainerRuntime.AppleContainer;
        global::Xunit.Assert.SkipUnless(await runtime.IsSupportedAsync(XunitCancellationToken), "apple/container is not available.");
        return (await runtime.GetDefaultDnsDomainAsync(XunitCancellationToken)).Domain;
    }
}
