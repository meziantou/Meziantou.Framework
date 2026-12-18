using System.Reflection;
using Meziantou.FuzzTesting;
using Meziantou.FuzzTesting.Core;
using Meziantou.FuzzTesting.Xunit;

namespace Meziantou.Framework.Fuzzing.Tests;

/// <summary>
/// Runs each target of the fuzz project once on the inputs of the repository: its seeds and its regressions. It does not
/// fuzz (<c>dotnet fuzz</c> does): it checks on every pull request that a fixed failure does not come back, and that a
/// change of the library does not break a target. fuzz/Directory.Build.targets compiles this file into every fuzz project
/// (fuzz/*.Fuzz).
/// </summary>
public sealed class FuzzReplayTests
{
    private static readonly Assembly FuzzAssembly = typeof(FuzzReplayTests).Assembly;

    private static readonly IReadOnlyList<FuzzTargetDescriptor> FuzzTargets = FuzzTargetDiscovery.Discover(FuzzAssembly);

    private static string ProjectName => FuzzAssembly.GetName().Name!;

    private static string RegressionsDirectory => Path.Combine(FuzzCampaigns.RepositoryRoot, "fuzz", ProjectName, "Regressions");

    public static TheoryData<FuzzRegressionCase> Targets => [.. FuzzTargets.Select(target => target.DeclaringType).Distinct().SelectMany(type => new FuzzRegressionTheoryAttribute(type) { OneCasePerTarget = true }.GetCases())];

    [Theory]
    [MemberData(nameof(Targets))]
    public void SeedsAndRegressionsPass(FuzzRegressionCase target) => target.Run();

    [Fact]
    public void TargetsAreValid()
    {
        Assert.NotEmpty(FuzzTargets);

        // The names identify the corpus and the issues of the targets, and the methods their folders of regressions
        Assert.Empty(FuzzTargets.GroupBy(target => target.Name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key));
        Assert.Empty(FuzzTargets.GroupBy(target => target.ShortName, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key));

        // Without seeds, the replay of the target is skipped
        Assert.Empty(FuzzTargets.Where(target => !target.Method.IsDefined(typeof(FuzzSeedSourceAttribute)) && !target.Method.IsDefined(typeof(FuzzSeedAttribute))).Select(target => target.Name));
    }

    [Fact]
    public void LibrariesAreCheckedBuilds()
    {
        // The libraries are built with their Debug.Assert (CheckedBuild, fuzz/Directory.Build.props), so a broken invariant
        // fails the seeds instead of passing silently
        static bool IsRepositoryAssembly(AssemblyName name) => name.Name!.StartsWith("Meziantou.", StringComparison.Ordinal) && !name.Name.StartsWith("Meziantou.FuzzTesting", StringComparison.Ordinal);

        var assemblies = new HashSet<Assembly>();
        var pending = new Queue<Assembly>([FuzzAssembly]);
        while (pending.TryDequeue(out var assembly))
        {
            if (!assemblies.Add(assembly))
                continue;

            foreach (var reference in assembly.GetReferencedAssemblies().Where(IsRepositoryAssembly))
            {
                pending.Enqueue(Assembly.Load(reference));
            }
        }

        // The fuzz project, the fuzz host, and at least one library. The sources of a source-only library are compiled into
        // the fuzz project, which declares it (SourceOnlyLibrary in the project file).
        var hasSourceOnlyLibrary = FuzzAssembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(attribute => attribute is { Key: "SourceOnlyLibrary", Value: not null and not "" });
        Assert.True(hasSourceOnlyLibrary || assemblies.Count >= 3, $"No library found: {string.Join(", ", assemblies.Select(assembly => assembly.GetName().Name))}");

        var notChecked = assemblies
            .Where(assembly => !assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(attribute => attribute is { Key: "CheckedBuild", Value: "true" }))
            .Select(assembly => assembly.GetName().Name)
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Empty(notChecked);
    }

    [Fact]
    public void RegressionsMatchATarget()
    {
        if (!Directory.Exists(RegressionsDirectory))
            return;

        // The inputs of the other folders would never run
        var names = FuzzTargets.Select(target => target.ShortName).ToHashSet(StringComparer.Ordinal);
        var unknownFolders = Directory.EnumerateFileSystemEntries(RegressionsDirectory).Select(path => Path.GetFileName(path)).Where(name => !names.Contains(name)).ToList();
        Assert.Empty(unknownFolders);

        // dotnet fuzz does not read the hidden files and the crash reports (*.txt)
        var ignoredFiles = Directory.EnumerateFiles(RegressionsDirectory, "*", SearchOption.AllDirectories).Where(path => Path.GetFileName(path) is ['.', ..] || Path.GetExtension(path) is ".txt").ToList();
        Assert.Empty(ignoredFiles);
    }

    [Fact]
    public void WeeklyCampaignFitsInItsTimeLimit()
    {
        // A job fuzzes each target of its shard for 5 minutes, and is cancelled after 180 minutes: 30 targets leave 30
        // minutes to build the project and to minimize the corpus. A project with more targets needs more shards.
        const int MaxTargetsPerJob = 30;
        var campaign = FuzzCampaigns.ReadAll().SingleOrDefault(campaign => campaign.Project == ProjectName);
        Assert.True(campaign is not null, $"Add {ProjectName} to FUZZ_PROJECTS in .github/workflows/{FuzzCampaigns.WorkflowName}.");
        Assert.True(FuzzTargets.Count <= MaxTargetsPerJob * campaign.Shards, $"{ProjectName} has {FuzzTargets.Count} targets for {campaign.Shards} shard(s).");
    }
}
