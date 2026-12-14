namespace Meziantou.Framework.Fuzzing.Tests;

/// <summary>The weekly campaign of a fuzz project.</summary>
/// <param name="Project">The name of the fuzz project.</param>
/// <param name="Component">The component label of the issues.</param>
/// <param name="Day">The night of the campaign, from Sunday (0).</param>
/// <param name="Shards">The number of jobs that share the targets of the project.</param>
internal sealed record FuzzCampaign(string Project, string Component, int Day, int Shards);
