using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Meziantou.Framework.Fuzzing.Tests;

public sealed class FuzzWorkflowTests
{
    [Fact]
    public void EveryFuzzProjectIsFuzzedWeekly()
    {
        // Each project is in fuzz/fuzz-projects.json, with the component label of its issues, which a manual run of the
        // workflow can select. The projects of a group of libraries share a component.
        var projects = GetProjects("*.Fuzz");
        var table = FuzzCampaigns.ReadAll();
        Assert.Equal(projects, table.Select(campaign => campaign.Project).Order(StringComparer.Ordinal));

        var workflows = GetFuzzWorkflows();
        var workflow = workflows.Single(workflow => workflow.Name is FuzzCampaigns.WorkflowName).Text;
        Assert.Equal(["all", .. table.Select(campaign => campaign.Component).Distinct(StringComparer.Ordinal)], Matches(workflow, @"^          - (?<value>[a-z0-9-]+)$"));
    }

    [Fact]
    public void EveryLibraryHasOneComponentLabel()
    {
        // eng/component-labels.json gives the component:* labels of the issues, and the folders of src/ of each one
        var components = ReadComponents();
        Assert.Equal(components.Select(component => component.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), components.Select(component => component.Name));
        Assert.All(components, component => Assert.NotEmpty(component.Projects));
        Assert.All(components, component => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", component.Name));

        // A missing project is only in the first list, a project that has two labels or no longer exists only in the second one
        var sourceDirectory = Path.Combine(FuzzCampaigns.RepositoryRoot, "src");
        var libraries = Directory.EnumerateDirectories(sourceDirectory)
            // Git does not remove the directory of a deleted project when it has ignored files
            .Where(directory => Directory.EnumerateFiles(directory, "*.csproj").Any() || Directory.EnumerateDirectories(directory).Any(child => Directory.EnumerateFiles(child, "*.csproj").Any()))
            .Select(directory => Path.GetFileName(directory))
            .Order(StringComparer.Ordinal);
        Assert.Equal(libraries, components.SelectMany(component => component.Projects).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EveryFuzzProjectHasTheComponentLabelOfItsLibrary()
    {
        var labels = ReadComponents().SelectMany(component => component.Projects, (component, project) => (component.Name, Project: project)).ToDictionary(item => item.Project, item => item.Name, StringComparer.Ordinal);
        Assert.All(FuzzCampaigns.ReadAll(), campaign =>
        {
            // The library has the name of the fuzz project. A fuzz project of several libraries (Meziantou.Framework.Dns.Fuzz)
            // has the label that the libraries it references share.
            var library = campaign.Project[..^".Fuzz".Length];
            string[] expected = labels.TryGetValue(library, out var label) ? [label] : [.. GetReferencedLibraries(campaign.Project).Select(reference => labels[reference]).Distinct(StringComparer.Ordinal)];
            Assert.Equal([$"{campaign.Project}: {campaign.Component}"], expected.Select(name => $"{campaign.Project}: {name}"));
        });
    }

    [Fact]
    public void FuzzWorkflowsAreSpreadOverTheWeek()
    {
        // The workflow of the fuzz projects has a schedule for each night of its projects, and the other fuzz workflows a
        // weekly one. The nights get the same number of fuzz campaigns, give or take one, so that a new project takes a
        // night with the fewest.
        var workflows = GetFuzzWorkflows();
        var table = FuzzCampaigns.ReadAll();
        Assert.Equal(table.Select(campaign => campaign.Day).Distinct().Order(), GetScheduledDays(workflows.Single(workflow => workflow.Name is FuzzCampaigns.WorkflowName).Text));

        var others = workflows.Where(workflow => workflow.Name is not FuzzCampaigns.WorkflowName).Select(workflow => GetScheduledDays(workflow.Text)).ToList();
        Assert.All(others, days => Assert.Single(days));

        var campaignsPerNight = Enumerable.Range(0, 7).Select(day => table.Count(campaign => campaign.Day == day) + others.Count(days => days[0] == day)).ToList();
        Assert.True(campaignsPerNight.Max() - campaignsPerNight.Min() <= 1, $"Fuzz campaigns per night, from Sunday: {string.Join(", ", campaignsPerNight)}");
    }

    [Fact]
    public void FuzzToolAndPackagesHaveTheSameVersion()
    {
        // dotnet fuzz instruments and runs the targets that the packages compile: a tool of another version can read the
        // targets differently. The fix of the engine for a defect of the campaigns is the update of both (for instance the
        // OutOfMemoryException of dotnet fuzz 1.0.8 while 10 workers loaded a large corpus).
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(FuzzCampaigns.RepositoryRoot, "dotnet-tools.json")));
        var toolVersion = manifest.RootElement.GetProperty("tools").GetProperty("meziantou.fuzztesting.tool").GetProperty("version").GetString();

        string[] projectFiles = [Path.Combine("fuzz", "Directory.Build.targets"), Path.Combine("fuzz", "Meziantou.Framework.Fuzzing", "Meziantou.Framework.Fuzzing.csproj")];
        var references = projectFiles
            .SelectMany(path => XDocument.Load(Path.Combine(FuzzCampaigns.RepositoryRoot, path)).Descendants("PackageReference"))
            .Where(reference => ((string?)reference.Attribute("Include"))?.StartsWith("Meziantou.FuzzTesting.", StringComparison.Ordinal) is true)
            .Select(reference => ((string?)reference.Attribute("Include"), (string?)reference.Attribute("Version")))
            .ToList();

        Assert.NotNull(toolVersion);
        Assert.Contains(references, reference => reference.Item1 is "Meziantou.FuzzTesting.Xunit");
        Assert.Contains(references, reference => reference.Item1 is "Meziantou.FuzzTesting.Abstractions");
        Assert.All(references, reference => Assert.Equal(toolVersion, reference.Item2));
    }

    private static List<(string Name, List<string> Projects)> ReadComponents()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(FuzzCampaigns.RepositoryRoot, "eng", "component-labels.json")));
        return [.. document.RootElement.EnumerateArray().Select(component => (
            component.GetProperty("name").GetString()!,
            component.GetProperty("projects").EnumerateArray().Select(project => project.GetString()!).ToList()))];
    }

    private static List<string> GetReferencedLibraries(string fuzzProject)
    {
        return [.. XDocument.Load(Path.Combine(FuzzCampaigns.RepositoryRoot, "fuzz", fuzzProject, fuzzProject + ".csproj")).Descendants("ProjectReference")
            .Select(reference => ((string?)reference.Attribute("Include"))?.Replace('\\', '/'))
            .Where(path => path?.Contains("/src/", StringComparison.Ordinal) is true)
            .Select(path => Path.GetFileNameWithoutExtension(path)!)];
    }

    private static List<string> GetProjects(string pattern)
    {
        return [.. Directory.EnumerateDirectories(Path.Combine(FuzzCampaigns.RepositoryRoot, "fuzz"), pattern)
            .Select(directory => Path.GetFileName(directory))
            // Git does not remove the directory of a deleted project when it has ignored files
            .Where(name => File.Exists(Path.Combine(FuzzCampaigns.RepositoryRoot, "fuzz", name, name + ".csproj")))
            .Order(StringComparer.Ordinal)];
    }

    private static List<(string Name, string Text)> GetFuzzWorkflows()
    {
        return [.. Directory.EnumerateFiles(FuzzCampaigns.WorkflowsDirectory, "fuzz-*.yml").Order(StringComparer.Ordinal).Select(path => (Path.GetFileName(path), File.ReadAllText(path).ReplaceLineEndings("\n")))];
    }

    // The days of the week of the schedules, at 3:00 in Toronto
    private static List<int> GetScheduledDays(string workflow)
    {
        return [.. Matches(workflow, @"^    - cron: '0 3 \* \* (?<value>[0-6])'[^\n]*\n      timezone: America/Toronto$").Select(day => int.Parse(day, CultureInfo.InvariantCulture))];
    }

    private static List<string> Matches(string text, [StringSyntax(StringSyntaxAttribute.Regex)] string pattern)
    {
        return [.. Regex.Matches(text, pattern, RegexOptions.Multiline, TimeSpan.FromSeconds(10)).Select(match => match.Groups["value"].Value)];
    }
}
