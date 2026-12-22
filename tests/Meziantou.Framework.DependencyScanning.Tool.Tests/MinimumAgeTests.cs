using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.DependencyScanning.Tool.Tests;

public sealed class MinimumAgeTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 3, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RecentVersionsAreSkipped_AndAnOlderCompatibleVersionIsSelected()
    {
        var versions = new[]
        {
            new PackageVersion("2.0.0", Now.UtcDateTime.AddDays(-2)),  // too recent
            new PackageVersion("1.5.0", Now.UtcDateTime.AddDays(-30)), // old enough
        };

        var (result, _, location) = await RunUpdateAsync(versions, minimumAge: 7);

        Assert.Equal("1.5.0", result);
        Assert.Equal("1.5.0", location.UpdatedValue);
    }

    [Fact]
    public async Task FilteringDisabled_SelectsLatestVersion()
    {
        var versions = new[]
        {
            new PackageVersion("2.0.0", Now.UtcDateTime.AddDays(-2)),
            new PackageVersion("1.5.0", Now.UtcDateTime.AddDays(-30)),
        };

        var (result, _, location) = await RunUpdateAsync(versions, minimumAge: 0);

        Assert.Equal("2.0.0", result);
        Assert.Equal("2.0.0", location.UpdatedValue);
    }

    [Fact]
    public async Task AllVersionsTooRecent_NoUpdate()
    {
        var versions = new[]
        {
            new PackageVersion("2.0.0", Now.UtcDateTime.AddDays(-1)),
            new PackageVersion("1.5.0", Now.UtcDateTime.AddDays(-3)),
        };

        var (result, _, location) = await RunUpdateAsync(versions, minimumAge: 7);

        Assert.Null(result);
        Assert.Null(location.UpdatedValue);
    }

    [Fact]
    public async Task VersionsWithoutPublishDate_AreNotFiltered_WhenTheSourceHasNoDates()
    {
        // Some sources (e.g. Docker) don't expose a publication date; those versions must remain eligible.
        var versions = new[]
        {
            new PackageVersion("2.0.0", PublishedDate: null),
        };

        var (result, _, location) = await RunUpdateAsync(versions, minimumAge: 7, versionsHavePublicationDates: false);

        Assert.Equal("2.0.0", result);
        Assert.Equal("2.0.0", location.UpdatedValue);
    }

    [Fact]
    public async Task VersionsWithoutPublishDate_AreSkipped_WhenTheSourceNormallyHasDates()
    {
        // A missing date from a source that normally reports them means the age could not be verified,
        // so the version must not silently bypass the filter.
        var versions = new[]
        {
            new PackageVersion("2.0.0", PublishedDate: null),
            new PackageVersion("1.5.0", Now.UtcDateTime.AddDays(-30)),
        };

        var (result, _, location) = await RunUpdateAsync(versions, minimumAge: 7);

        Assert.Equal("1.5.0", result);
        Assert.Equal("1.5.0", location.UpdatedValue);
    }

    [Fact]
    public async Task VersionsWithoutPublishDate_AreNotFiltered_WhenFilteringIsDisabled()
    {
        var versions = new[]
        {
            new PackageVersion("2.0.0", PublishedDate: null),
        };

        var (result, _, location) = await RunUpdateAsync(versions, minimumAge: 0);

        Assert.Equal("2.0.0", result);
        Assert.Equal("2.0.0", location.UpdatedValue);
    }

    [Fact]
    public async Task GetUpdatedVersionDoesNotUpdateDependency()
    {
        var location = new RecordingLocation();
        var dependency = new Dependency("Sample.Package", "1.0.0", DependencyType.NuGet, nameLocation: null, versionLocation: location);
        var updater = new FakePackageUpdater(CreateContext(minimumAge: 0), [new PackageVersion("2.0.0", PublishedDate: null)], versionsHavePublicationDates: false);

        var result = await updater.GetUpdatedVersionAsync(dependency, XunitCancellationToken);

        Assert.Equal("2.0.0", result);
        Assert.Null(location.UpdatedValue);
    }

    [Fact]
    public async Task DependencyWithoutNameIsUpdated()
    {
        // global.json reports its SDK version without a name; such dependencies must still be considered.
        var location = new RecordingLocation();
        var dependency = new Dependency(name: null, "1.0.0", DependencyType.DotNetSdk, nameLocation: null, versionLocation: location);
        var updater = new FakePackageUpdater(CreateContext(minimumAge: 0), [new PackageVersion("2.0.0", PublishedDate: null)]);

        var result = await updater.UpdateAsync(dependency, XunitCancellationToken);

        Assert.Equal("2.0.0", result);
        Assert.Equal("2.0.0", location.UpdatedValue);
    }

    [Theory]
    [InlineData("1.0.0", "3.1.0")]
    [InlineData("^1.0.0", "^3.1.0")]
    [InlineData("~1.0.0", "~3.1.0")]
    [InlineData(">=1.0.0", ">=3.1.0")]
    [InlineData("=1.0.0", "=3.1.0")]
    // '1' and '=1' mean any '1.x.x', so the new version must stay a range too
    [InlineData("1", "3")]
    [InlineData("1.0", "3.1")]
    [InlineData("=1", "=3")]
    [InlineData("^1.1", "^3.1.0")]
    [InlineData("3", null)]
    [InlineData("3.0", "3.1")]
    [InlineData("3.1", null)]
    [InlineData(">1.0.0", null)]
    [InlineData("<2.0.0", null)]
    [InlineData("<=2.0.0", null)]
    public async Task NpmRangeIsUpdatedOnlyWhenItStillContainsTheNewVersion(string currentVersion, string? expectedVersion)
    {
        var location = new RecordingLocation();
        var dependency = new Dependency("foo", currentVersion, DependencyType.Npm, nameLocation: null, versionLocation: location);
        var updater = new FakePackageUpdater(CreateContext(minimumAge: 0), [new PackageVersion("1.0.0", PublishedDate: null), new PackageVersion("1.5.0", PublishedDate: null), new PackageVersion("3.1.0", PublishedDate: null)], versionsHavePublicationDates: false)
        {
            VersioningStrategy = NpmVersioningStrategy.Instance,
        };

        var result = await updater.UpdateAsync(dependency, XunitCancellationToken);

        Assert.Equal(expectedVersion, result);
        Assert.Equal(expectedVersion, location.UpdatedValue);
    }

    private static async Task<(string? Result, Dependency Dependency, RecordingLocation Location)> RunUpdateAsync(PackageVersion[] versions, int minimumAge, bool versionsHavePublicationDates = true)
    {
        var location = new RecordingLocation();
        var dependency = new Dependency("Sample.Package", "1.0.0", DependencyType.NuGet, nameLocation: null, versionLocation: location);

        var updater = new FakePackageUpdater(CreateContext(minimumAge), versions, versionsHavePublicationDates);

        var result = await updater.UpdateAsync(dependency, XunitCancellationToken);
        return (result, dependency, location);
    }

    private static UpdaterContext CreateContext(int minimumAge)
    {
        return new UpdaterContext(new CommandDiagnostics(TextWriter.Null), new UpdaterServices { TimeProvider = new FakeTimeProvider(Now) })
        {
            MinimumAge = minimumAge,
        };
    }

    private sealed class FakePackageUpdater(UpdaterContext context, PackageVersion[] versions, bool versionsHavePublicationDates = true) : PackageUpdater(context)
    {
        public override VersioningStrategy VersioningStrategy { get; set; } = NuGetVersioningStrategy.Instance;

        protected override bool VersionsHavePublicationDates => versionsHavePublicationDates;

        protected override bool IsSupported(Dependency dependency) => true;

        protected override Task<PackageVersionList> GetVersionsAsync(Dependency dependency, CancellationToken cancellationToken) => Task.FromResult(new PackageVersionList(versions));

        public override Task UpdateLockFileAsync(FullPath rootDirectory, FullPath repositoryRoot, IEnumerable<Dependency> updatedDependencies, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingLocation : Location
    {
        public RecordingLocation()
            : base(fileSystem: null!, filePath: "memory")
        {
        }

        public string? UpdatedValue { get; private set; }

        public override bool IsUpdatable => true;

        protected override Task UpdateCoreAsync(string? oldValue, string newValue, CancellationToken cancellationToken)
        {
            UpdatedValue = newValue;
            return Task.CompletedTask;
        }
    }
}
