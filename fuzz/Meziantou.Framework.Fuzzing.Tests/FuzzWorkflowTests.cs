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
        // workflow can select
        var projects = GetProjects("*.Fuzz");
        var table = FuzzCampaigns.ReadAll();
        Assert.Equal(projects, table.Select(campaign => campaign.Project).Order(StringComparer.Ordinal));

        var workflows = GetFuzzWorkflows();
        var workflow = workflows.Single(workflow => workflow.Name is FuzzCampaigns.WorkflowName).Text;
        Assert.Equal(["all", .. table.Select(campaign => campaign.Component)], Matches(workflow, @"^          - (?<value>[a-z-]+)$"));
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
