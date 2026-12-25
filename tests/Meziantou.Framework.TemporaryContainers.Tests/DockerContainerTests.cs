using Meziantou.Xunit;

namespace Meziantou.Framework.TemporaryContainers.Tests;

// Each test starts its own container. Running them all at once saturates the CI agents and makes the container
// runtimes fail transiently (image pull races, port collisions), so this class does not run in parallel.
[TestClass(DisableParallelization = true)]
public sealed class DockerContainerTests() : ContainerRuntimeTestsBase(ContainerRuntime.Docker)
{
    // The Linux CI agents ship the Docker daemon, so a missing docker there means the CI setup regressed. Skipping would hide it.
    // The Windows agents are left out on purpose: their docker is flaky enough that requiring it would fail runs for reasons unrelated to the change under test.
    protected override bool IsRuntimeRequired => OperatingSystem.IsLinux() && TestEnvironment.IsOnGitHubActions();

    [Fact]
    public Task PauseAndUnpause() => AssertPauseUnpauseAsync();

    [Fact]
    public Task WaitForHealthcheck_WaitsUntilTheContainerIsHealthy() => AssertWaitForHealthcheckAsync();

    [Fact]
    public Task StartAsync_ContainerExitsBeforeTheReadyMessage_ReportsWhatTheContainerPrinted() => AssertStartFailureReportsContainerOutputAsync();

    [Fact]
    public Task FailedCommand_ReportsWhatTheRuntimeComplainedAbout() => AssertFailedCommandReportsWhatTheRuntimeComplainedAboutAsync();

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
