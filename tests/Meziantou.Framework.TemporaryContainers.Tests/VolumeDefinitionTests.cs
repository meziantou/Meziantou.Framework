using System.Collections.Concurrent;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Tests;

public sealed class VolumeDefinitionTests
{
    [Fact]
    public void CreateVolume_GeneratesANameEveryRuntimeAccepts()
    {
        var first = new VolumeDefinition().CreateVolume().Name;
        var second = new VolumeDefinition().CreateVolume().Name;

        Assert.NotEqual(first, second);
        Assert.StartsWith("meziantou-tc-", first);
        Assert.All(first, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-', $"'{c}' is not accepted in a volume name."));
    }

    [Fact]
    public void CreateVolume_DerivesADeterministicNameFromTheReuseId()
    {
        var definition = new VolumeDefinition { ReuseId = "my/reuse:id" };

        var name = definition.CreateVolume().Name;

        Assert.Equal(name, definition.CreateVolume().Name);
        Assert.StartsWith("meziantou-tc-my-reuse-id-", name);
        Assert.All(name, c => Assert.True(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-', $"'{c}' is not accepted in a volume name."));
    }

    [Fact]
    public void CreateVolume_KeepsTheNameOfAReuseIdThatIsAlreadyAValidName()
    {
        // The volumes created by an earlier version of the library are still found.
        Assert.Equal("meziantou-tc-my-reuse-id", new VolumeDefinition { ReuseId = "my-reuse-id" }.CreateVolume().Name);
    }

    [Fact]
    public void CreateVolume_DifferentReuseIdsNeverShareAName()
    {
        // Replacing the characters a runtime rejects maps several identifiers to one name, which would silently share data.
        string[] reuseIds = ["db:pg", "db/pg", "db-pg", "db pg"];

        var names = reuseIds.Select(reuseId => new VolumeDefinition { ReuseId = reuseId }.CreateVolume().Name).ToArray();

        Assert.HasCount(reuseIds.Length, names.Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public async Task CreateVolume_TheDefinitionOfTheVolumeCannotBeChanged()
    {
        await using var volume = new VolumeDefinition().CreateVolume();

        Assert.True(volume.Definition.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => volume.Definition.ReuseId = "reuse");
        Assert.Throws<InvalidOperationException>(() => volume.Definition.Labels.Add("a", "1"));
        Assert.Throws<InvalidOperationException>(() => volume.Definition.DriverOptions.Add("size", "10m"));
    }

    [Fact]
    public void CreateVolume_KeepsAnExplicitName()
    {
        var volume = new VolumeDefinition { Name = "my-volume" }.CreateVolume();

        Assert.Equal("my-volume", volume.Name);
    }

    [Fact]
    public void CreateVolume_DeepClonesDefinition()
    {
        var definition = new VolumeDefinition();
        definition.Labels.Add("a", "1");
        definition.DriverOptions.Add("size", "10m");

        var volume = definition.CreateVolume();

        definition.Labels.Add("b", "2");
        definition.DriverOptions.Add("type", "tmpfs");

        Assert.True(volume.Definition.Labels.Contains("a"));
        Assert.False(volume.Definition.Labels.Contains("b"));
        Assert.True(volume.Definition.DriverOptions.Contains("size"));
        Assert.False(volume.Definition.DriverOptions.Contains("type"));
    }

    [Fact]
    public void CopyConstructor_CopiesScalarProperties()
    {
        var original = new VolumeDefinition
        {
            Runtime = ContainerRuntime.Podman,
            Name = "name",
            Driver = "local",
            ReuseId = "reuse",
        };

        var copy = new VolumeDefinition(original);

        Assert.Equal(ContainerRuntime.Podman, copy.Runtime);
        Assert.Equal("name", copy.Name);
        Assert.Equal("local", copy.Driver);
        Assert.Equal("reuse", copy.ReuseId);
    }

    [Fact]
    public async Task EnsureCreatedAsync_CreatesTheVolumeOnce()
    {
        var runtime = new RecordingRuntime();
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        await volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.EnsureCreatedAsync(XunitCancellationToken);

        Assert.Equal([volume.Name], runtime.Created);
    }

    [Fact]
    public async Task DisposeAsync_RemovesTheVolumeItCreated()
    {
        var runtime = new RecordingRuntime();
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        await volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.DisposeAsync();

        Assert.Equal([volume.Name], runtime.Deleted);
    }

    [Fact]
    public async Task DisposeAsync_KeepsAVolumeThatAlreadyExisted()
    {
        var runtime = new RecordingRuntime();
        runtime.Volumes.TryAdd("my-volume", "another-instance");
        var volume = new VolumeDefinition { Runtime = runtime, Name = "my-volume" }.CreateVolume();

        await volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.DisposeAsync();

        Assert.Empty(runtime.Created);
        Assert.Empty(runtime.Deleted);
    }

    [Fact]
    public async Task DisposeAsync_KeepsAReusedVolume()
    {
        var runtime = new RecordingRuntime();
        var volume = new VolumeDefinition { Runtime = runtime, ReuseId = "reuse" }.CreateVolume();

        await volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.DisposeAsync();

        Assert.Equal([volume.Name], runtime.Created);
        Assert.Empty(runtime.Deleted);
    }

    [Fact]
    public async Task EnsureCreatedAsync_CreatesTheVolumeOnceWhenCalledConcurrently()
    {
        // Several containers mounting the volume start at the same time, and would otherwise all see it missing.
        var runtime = new RecordingRuntime { CreationDelay = TimeSpan.FromMilliseconds(50) };
        await using var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => volume.EnsureCreatedAsync(XunitCancellationToken)));

        Assert.Equal([volume.Name], runtime.Created);
    }

    [Fact]
    public async Task EnsureCreatedAsync_AdoptsAVolumeAnotherProcessCreatedInTheMeantime()
    {
        // A runtime that rejects an existing name fails the creation: the volume that won the race is used, not removed.
        var runtime = new RecordingRuntime { CreatedConcurrently = true, RejectExistingNames = true };
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        await volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.DisposeAsync();

        Assert.Empty(runtime.Deleted);
    }

    [Fact]
    public async Task DisposeAsync_KeepsAVolumeAnotherProcessCreatedWhenTheRuntimeAcceptsTheExistingName()
    {
        // Docker answers the creation of an existing volume with a success and leaves its labels alone, so the labels
        // are what tell that another instance created it.
        var runtime = new RecordingRuntime { CreatedConcurrently = true };
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        await volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.DisposeAsync();

        Assert.Empty(runtime.Deleted);
    }

    [Fact]
    public async Task DisposeAsync_KeepsAVolumeWithoutLabelsThatWasCreatedInTheMeantime()
    {
        // `docker volume create` run by somebody else between the probe and the creation
        var runtime = new RecordingRuntime { CreatedConcurrently = true, ConcurrentInstanceId = null };
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        await volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.DisposeAsync();

        Assert.Empty(runtime.Deleted);
        Assert.Contains(volume.Name, runtime.Volumes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DisposeAsync_RemovesTheVolumeWhoseCreationWasCanceled(bool createAgain)
    {
        var runtime = new RecordingRuntime { CreationDelay = TimeSpan.FromMilliseconds(200) };
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => volume.EnsureCreatedAsync(cts.Token));
        if (createAgain)
            await volume.EnsureCreatedAsync(XunitCancellationToken);

        await volume.DisposeAsync();

        Assert.Equal([volume.Name], runtime.Created);
        Assert.Empty(runtime.Volumes);
    }

    [Fact]
    public async Task DisposeAsync_DoesNotWaitForAVolumeTheRuntimeRefused()
    {
        var runtime = new RecordingRuntime { RefuseCreation = true };
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();
        await Assert.ThrowsAsync<ContainerRuntimeException>(() => volume.EnsureCreatedAsync(XunitCancellationToken));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await volume.DisposeAsync();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"The disposal took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task DisposeAsync_RemovesTheVolumeThatIsBeingCreated()
    {
        var runtime = new RecordingRuntime { CreationDelay = TimeSpan.FromMilliseconds(200) };
        var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        var creation = volume.EnsureCreatedAsync(XunitCancellationToken);
        await volume.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => creation);
        Assert.Equal([volume.Name], runtime.Created);
        Assert.Empty(runtime.Volumes);
    }

    [Fact]
    public async Task DeleteAsync_ReportsAVolumeThatSurvived()
    {
        var runtime = new RecordingRuntime { IgnoreDeletions = true };
        await using var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();
        await volume.EnsureCreatedAsync(XunitCancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => volume.DeleteAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task StartAsync_CreatesTheMountedVolume()
    {
        var runtime = new RecordingRuntime();
        await using var volume = new VolumeDefinition { Runtime = runtime }.CreateVolume();

        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = runtime };
        definition.Mounts.AddVolume(volume, "/data");

        await using var container = definition.CreateContainer();
        await container.StartAsync(XunitCancellationToken);

        Assert.Equal([volume.Name], runtime.Created);
    }

    [Fact]
    public async Task StartAsync_RejectsAVolumeFromAnotherRuntime()
    {
        var containerRuntime = new RecordingRuntime();
        await using var volume = new VolumeDefinition { Runtime = new RecordingRuntime() }.CreateVolume();

        var definition = new ContainerDefinition(ImageSource.FromExisting("sha256:test")) { Runtime = containerRuntime };
        definition.Mounts.AddVolume(volume, "/data");

        await using var container = definition.CreateContainer();

        await Assert.ThrowsAsync<InvalidOperationException>(() => container.StartAsync(XunitCancellationToken));
    }

    /// <summary>A runtime that keeps its volumes in memory, so the ownership rules can be exercised without a daemon.</summary>
    private sealed class RecordingRuntime : ContainerRuntime
    {
        public RecordingRuntime()
            : base("Recording")
        {
        }

        public ConcurrentDictionary<string, string?> Volumes { get; } = new(StringComparer.Ordinal);

        public TimeSpan CreationDelay { get; init; }

        /// <summary>Mimics another process that creates the volume between the probe and the creation.</summary>
        public bool CreatedConcurrently { get; init; }

        /// <summary>The instance label of the volume the other process creates.</summary>
        public string? ConcurrentInstanceId { get; init; } = "another-instance";

        /// <summary>Mimics a runtime that fails the creation of a volume whose name exists, as podman does.</summary>
        public bool RejectExistingNames { get; init; }

        /// <summary>Mimics a runtime that does not know the driver of the volume.</summary>
        public bool RefuseCreation { get; init; }

        public ConcurrentQueue<string> Created { get; } = new();

        public List<string> Deleted { get; } = [];

        /// <summary>Mimics a runtime that reports success but leaves the volume behind, as it does when a container still uses it.</summary>
        public bool IgnoreDeletions { get; set; }

        public override Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        internal override async Task CreateVolumeAsync(VolumeDefinition definition, string name, string instanceId, CancellationToken cancellationToken)
        {
            await Task.Delay(CreationDelay, cancellationToken);
            if (RefuseCreation)
                throw new ContainerRuntimeException("unknown driver");

            if (CreatedConcurrently)
                Volumes.TryAdd(name, ConcurrentInstanceId);

            if (!Volumes.TryAdd(name, instanceId) && RejectExistingNames)
                throw new ContainerRuntimeException("volume already exists");

            Created.Enqueue(name);
        }

        internal override Task<IReadOnlyDictionary<string, string>?> GetVolumeLabelsAsync(string name, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Volumes.TryGetValue(name, out var instanceId))
                return Task.FromResult<IReadOnlyDictionary<string, string>?>(null);

            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            if (instanceId is not null)
                labels[ResourceLabels.Instance] = instanceId;

            return Task.FromResult<IReadOnlyDictionary<string, string>?>(labels);
        }

        internal override Task DeleteVolumeAsync(string name, CancellationToken cancellationToken)
        {
            Deleted.Add(name);
            if (!IgnoreDeletions)
                Volumes.TryRemove(name, out _);

            return Task.CompletedTask;
        }

        internal override Task<bool> VolumeExistsAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Volumes.ContainsKey(name));

        internal override Task<string> EnsureCreatedAsync(ContainerDefinition definition, CancellationToken cancellationToken) => Task.FromResult("id");

        internal override Task StartAsync(string id, CancellationToken cancellationToken) => Task.CompletedTask;

        internal override Task DeleteAsync(string id, CancellationToken cancellationToken) => Task.CompletedTask;

        internal override Task<ContainerInfo> InspectAsync(string id, CancellationToken cancellationToken)
            => Task.FromResult(new ContainerInfo { Id = id, Name = "name", State = ContainerState.Running });

        internal override IAsyncEnumerable<LogEntry> GetLogsAsync(string id, ContainerLogsOptions options, CancellationToken cancellationToken) => AsyncEnumerable.Empty<LogEntry>();

        internal override IReadOnlyDictionary<int, int> ResolvePortMap(ContainerInfo info, ContainerDefinition definition) => new Dictionary<int, int>();
    }
}
