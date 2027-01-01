using Meziantou.Framework.Yaml.Nodes;
using static Meziantou.Framework.DependencyScanning.Internals.YamlParserUtilities;

namespace Meziantou.Framework.DependencyScanning.Scanners;

/// <summary>
/// Scans Helm Chart.yaml files, and the requirements.yaml files of apiVersion v1 charts, for chart dependencies.
/// The dependency name is the chart <c>name</c>; the <c>repository</c>
/// (a URL, or an <c>@name</c> / <c>alias:name</c> reference to a configured repository) and the <c>alias</c> are reported in
/// <see cref="Dependency.Metadata"/> under the <c>repository</c> and <c>alias</c> keys.
/// </summary>
public sealed class HelmChartDependencyScanner : DependencyScanner
{
    protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.HelmChart];

    protected override bool ShouldScanFileCore(CandidateFileContext context)
    {
        // requirements.yaml holds the dependencies of apiVersion v1 charts
        return context.HasFileName("Chart.yaml", ignoreCase: true)
            || context.HasFileName("Chart.yml", ignoreCase: true)
            || context.HasFileName("requirements.yaml", ignoreCase: true);
    }

    public override ValueTask ScanAsync(ScanFileContext context)
    {
        var yaml = LoadYamlFile(context);
        if (yaml is null)
            return ValueTask.CompletedTask;

        foreach (var document in yaml.Stream)
        {
            if (document.Contents is not YamlMapping rootNode)
                continue;

            // https://helm.sh/docs/topics/charts/#the-chartyaml-file
            var dependenciesNode = GetProperty(rootNode, "dependencies", StringComparison.Ordinal);
            if (dependenciesNode is YamlSequence dependencies)
            {
                foreach (var dependency in dependencies)
                {
                    var nameNode = GetProperty(dependency, "name", StringComparison.Ordinal);
                    var name = GetScalarValue(nameNode);

                    // Several dependencies can share a name with an anchor, such as a chart declared under two aliases
                    if (string.IsNullOrEmpty(name) || !yaml.TryMarkAsReported(dependency, nameNode))
                        continue;

                    var versionNode = GetProperty(dependency, "version", StringComparison.Ordinal);
                    var repository = GetScalarValue(GetProperty(dependency, "repository", StringComparison.Ordinal));
                    var alias = GetScalarValue(GetProperty(dependency, "alias", StringComparison.Ordinal));
                    context.ReportDependency(
                        this,
                        name,
                        GetScalarValue(versionNode),
                        DependencyType.HelmChart,
                        nameLocation: yaml.GetLocation(nameNode),
                        versionLocation: yaml.GetLocation(versionNode),
                        tags: [],
                        metadata: [
                            KeyValuePair.Create<string, object?>("repository", repository),
                            KeyValuePair.Create<string, object?>("alias", alias),
                        ]);
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}
