using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.DependencyScanning.Locations;
using Meziantou.Framework.Yaml.Nodes;
using static Meziantou.Framework.DependencyScanning.Internals.AzurePipelinesExpression;
using static Meziantou.Framework.DependencyScanning.Internals.YamlParserUtilities;

namespace Meziantou.Framework.DependencyScanning.Scanners;

/// <summary>Scans Azure DevOps pipeline YAML files for VM pool images, tasks, templates, container images, and repository and package resources.</summary>
public sealed class AzureDevOpsScanner : DependencyScanner
{
    // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/jobs-deployment-strategy?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
    private static readonly string[] DeploymentStrategies = ["runOnce", "rolling", "canary"];
    private static readonly string[] DeploymentLifecycleHooks = ["preDeploy", "deploy", "routeTraffic", "postRouteTraffic"];
    private static readonly string[] DeploymentOnHooks = ["success", "failure"];

    // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/resources-repositories-repository?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
    private static readonly string[] RepositoryTypes = ["git", "github", "githubenterprise", "bitbucket"];

    protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } =
    [
        DependencyType.AzureDevOpsVMPool,
        DependencyType.AzureDevOpsTask,
        DependencyType.AzureDevOpsTemplate,
        DependencyType.GitReference,
        DependencyType.DockerImage,
        DependencyType.Npm,
        DependencyType.NuGet,
    ];

    protected override bool ShouldScanFileCore(CandidateFileContext context)
    {
        // https://docs.github.com/en/free-pro-team@latest/actions/reference/workflow-syntax-for-github-actions#about-yaml-syntax-for-workflows
        if (context.HasExtension([".yml", ".yaml"], ignoreCase: false))
        {
            return true;
        }

        return false;
    }

    public override ValueTask ScanAsync(ScanFileContext context)
    {
        // Every YAML file is a candidate, including the ones that are not valid YAML on purpose, such as the templates of a Helm chart
        var fileName = Path.GetFileName(context.FullPath.AsSpan()).TrimStart('.');
        var yaml = LoadYamlFile(context, reportInvalidFile: fileName.StartsWith("azure-pipelines", StringComparison.OrdinalIgnoreCase));
        if (yaml is null)
            return ValueTask.CompletedTask;

        foreach (var document in yaml.Stream)
        {
            if (document.Contents is not YamlMapping rootNode)
                continue;

            var pipeline = new Pipeline(yaml, GetContainerAliases(rootNode));
            ScanTemplateContent(pipeline, rootNode);
            ScanVariables(pipeline, rootNode);

            // A pipeline with a single implicit job declares its steps and services at the root. A docker-compose file also
            // has a root services mapping, but no steps.
            ScanJobContainers(pipeline, rootNode, scanServices: GetPropertyValues(rootNode, "steps").Count > 0);
            ScanResources(pipeline, rootNode);
            ScanParameters(pipeline, rootNode);

            // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/extends?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
            foreach (var extends in GetPropertyValues(rootNode, "extends"))
            {
                ScanTemplate(pipeline, extends);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Scans the stages, the jobs, the steps and the pool of a pipeline, or the ones given to a template as parameters.</summary>
    private void ScanTemplateContent(Pipeline pipeline, YamlNode node)
    {
        ScanPool(pipeline, node);
        ScanStages(pipeline, node);
        ScanJobs(pipeline, node);
        ScanSteps(pipeline, node);
    }

    // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/parameters?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
    private void ScanParameters(Pipeline pipeline, YamlNode node)
    {
        foreach (var parameters in GetPropertyValues(node, "parameters"))
        {
            // parameters: { <name>: <default value> }
            if (parameters is YamlMapping)
            {
                ScanTemplateContent(pipeline, parameters);
                continue;
            }

            // parameters: [{ name: <name>, type: <type>, default: <default value> }]
            foreach (var parameter in GetElements(parameters))
            {
                var type = GetPropertyValues(parameter, "type").Select(GetScalarValue).FirstOrDefault();
                foreach (var defaultValue in GetPropertyValues(parameter, "default"))
                {
                    switch (type)
                    {
                        case "step":
                            ScanStep(pipeline, defaultValue);
                            break;

                        case "stepList":
                            ScanStepList(pipeline, defaultValue);
                            break;

                        case "job" or "deployment":
                            ScanJob(pipeline, defaultValue);
                            break;

                        case "jobList" or "deploymentList":
                            ScanJobList(pipeline, defaultValue);
                            break;

                        case "stage":
                            ScanStage(pipeline, defaultValue);
                            break;

                        case "stageList":
                            ScanStageList(pipeline, defaultValue);
                            break;
                    }
                }
            }
        }
    }

    // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/pool?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
    private void ScanPool(Pipeline pipeline, YamlNode node)
    {
        foreach (var pool in GetPropertyValues(node, "pool"))
        {
            foreach (var vmImage in GetPropertyValues(pool, "vmImage"))
            {
                if (GetScalarValue(vmImage) is { } value && pipeline.Yaml.TryMarkAsReported(vmImage))
                {
                    ReportDependency(pipeline, name: null, nameLocation: null, value, pipeline.Yaml.GetLocation(vmImage), DependencyType.AzureDevOpsVMPool, metadata: []);
                }
            }
        }
    }

    private void ScanTemplate(Pipeline pipeline, YamlNode node)
    {
        var templates = GetPropertyValues(node, "template");
        foreach (var template in templates)
        {
            ReportReference(pipeline, template, DependencyType.AzureDevOpsTemplate);
        }

        // The stages, jobs, steps and pool a template receives, as in the pipelines that extend a template
        if (templates.Count > 0)
        {
            foreach (var parameters in GetPropertyValues(node, "parameters"))
            {
                ScanTemplateContent(pipeline, parameters);
            }
        }
    }

    /// <summary>Reports a task or a template, <c>name@version</c>.</summary>
    private void ReportReference(Pipeline pipeline, YamlNode node, DependencyType type)
    {
        var value = GetScalarValue(node);
        if (string.IsNullOrEmpty(value))
            return;

        var separatorIndex = AzurePipelinesExpression.IndexOf(value, '@');
        var name = separatorIndex < 0 ? value : value[..separatorIndex];

        // The name is unknown until the pipeline runs
        if (HasOnlyExpressions(name) || !pipeline.Yaml.TryMarkAsReported(node))
            return;

        var context = pipeline.Yaml.Context;
        var nameLocation = AzurePipelinesExpression.Contains(name) ? new NonUpdatableLocation(context) : pipeline.Yaml.GetLocation(node, start: 0, length: name.Length);
        var version = separatorIndex < 0 ? null : value[(separatorIndex + 1)..];
        var versionLocation = version is null ? null : pipeline.Yaml.GetLocation(node, start: separatorIndex + 1, length: version.Length);
        ReportDependency(pipeline, name, nameLocation, version, versionLocation, type, metadata: []);
    }

    private void ReportDependency(Pipeline pipeline, string? name, Location? nameLocation, string? version, Location? versionLocation, DependencyType type, ReadOnlySpan<KeyValuePair<string, object?>> metadata)
    {
        // A version that contains an expression is only known when the pipeline runs
        var isResolved = version is null || !AzurePipelinesExpression.Contains(version);
        pipeline.Yaml.Context.ReportDependency(
            this,
            name,
            rawVersion: version,
            resolvedVersion: isResolved ? version : null,
            type,
            nameLocation,
            rawVersionLocation: versionLocation,
            resolvedVersionLocation: isResolved ? versionLocation : null,
            tags: [],
            metadata);
    }

    // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/stages?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
    private void ScanStages(Pipeline pipeline, YamlNode node)
    {
        foreach (var stages in GetPropertyValues(node, "stages"))
        {
            ScanStageList(pipeline, stages);
        }
    }

    private void ScanStageList(Pipeline pipeline, YamlNode stages)
    {
        foreach (var stage in GetElements(stages))
        {
            ScanStage(pipeline, stage);
        }
    }

    private void ScanStage(Pipeline pipeline, YamlNode stage)
    {
        ScanTemplate(pipeline, stage);
        ScanPool(pipeline, stage);
        ScanVariables(pipeline, stage);
        ScanJobs(pipeline, stage);
    }

    // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/jobs?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
    private void ScanJobs(Pipeline pipeline, YamlNode node)
    {
        foreach (var jobs in GetPropertyValues(node, "jobs"))
        {
            ScanJobList(pipeline, jobs);
        }
    }

    private void ScanJobList(Pipeline pipeline, YamlNode jobs)
    {
        foreach (var job in GetElements(jobs))
        {
            ScanJob(pipeline, job);
        }
    }

    private void ScanJob(Pipeline pipeline, YamlNode job)
    {
        ScanTemplate(pipeline, job);
        ScanPool(pipeline, job);
        ScanVariables(pipeline, job);
        ScanSteps(pipeline, job);
        ScanJobContainers(pipeline, job, scanServices: true);
        ScanDeploymentStrategy(pipeline, job);
    }

    // strategy: runOnce|rolling|canary -> preDeploy|deploy|routeTraffic|postRouteTraffic|on.success|on.failure -> steps
    private void ScanDeploymentStrategy(Pipeline pipeline, YamlNode node)
    {
        foreach (var strategyNode in GetPropertyValues(node, "strategy"))
        {
            foreach (var strategy in DeploymentStrategies.SelectMany(name => GetPropertyValues(strategyNode, name)))
            {
                foreach (var hook in DeploymentLifecycleHooks.SelectMany(name => GetPropertyValues(strategy, name)))
                {
                    ScanDeploymentHook(pipeline, hook);
                }

                foreach (var on in GetPropertyValues(strategy, "on"))
                {
                    foreach (var hook in DeploymentOnHooks.SelectMany(name => GetPropertyValues(on, name)))
                    {
                        ScanDeploymentHook(pipeline, hook);
                    }
                }
            }
        }
    }

    private void ScanDeploymentHook(Pipeline pipeline, YamlNode hook)
    {
        ScanPool(pipeline, hook);
        ScanSteps(pipeline, hook);
    }

    private void ScanSteps(Pipeline pipeline, YamlNode node)
    {
        foreach (var steps in GetPropertyValues(node, "steps"))
        {
            ScanStepList(pipeline, steps);
        }
    }

    private void ScanStepList(Pipeline pipeline, YamlNode steps)
    {
        foreach (var step in GetElements(steps))
        {
            ScanStep(pipeline, step);
        }
    }

    private void ScanStep(Pipeline pipeline, YamlNode step)
    {
        foreach (var task in GetPropertyValues(step, "task"))
        {
            ReportReference(pipeline, task, DependencyType.AzureDevOpsTask);
        }

        ScanTemplate(pipeline, step);
    }

    private void ScanJobContainers(Pipeline pipeline, YamlNode node, bool scanServices)
    {
        foreach (var container in GetPropertyValues(node, "container"))
        {
            ScanContainer(pipeline, container);
        }

        if (!scanServices)
            return;

        // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/jobs-job?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
        // services: { <name>: <container resource alias | image | container> }
        foreach (var services in GetPropertyValues(node, "services"))
        {
            foreach (var (_, service) in GetProperties(services))
            {
                ScanContainer(pipeline, service);
            }
        }
    }

    private void ScanContainer(Pipeline pipeline, YamlNode? containerNode)
    {
        if (containerNode is YamlMapping)
        {
            foreach (var image in GetPropertyValues(containerNode, "image"))
            {
                pipeline.Yaml.ReportDockerImage(this, image);
            }

            return;
        }

        // container: <alias> references resources.containers[].container, whose image is reported from the resource.
        // The resource may be declared in another file (the pipeline that includes a template), and the value may be an
        // expression, so a value is only reported when it is certainly an image: it has a tag, a digest or a path.
        if (GetScalarValue(containerNode) is { } alias && pipeline.ContainerAliases.Contains(alias))
            return;

        pipeline.Yaml.ReportDockerImage(this, containerNode, requireQualifiedReference: true);
    }

    // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/variables-template?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
    private void ScanVariables(Pipeline pipeline, YamlNode node)
    {
        foreach (var variables in GetPropertyValues(node, "variables"))
        {
            // variables: { <name>: <value> } has no template
            foreach (var variable in GetElements(variables))
            {
                ScanTemplate(pipeline, variable);
            }
        }
    }

    private static HashSet<string> GetContainerAliases(YamlNode node)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var container in GetResources(node, "containers"))
        {
            foreach (var alias in GetPropertyValues(container, "container"))
            {
                if (GetScalarValue(alias) is { } value)
                {
                    result.Add(value);
                }
            }
        }

        return result;
    }

    private static List<YamlNode> GetResources(YamlNode node, string kind)
    {
        return [.. GetPropertyValues(node, "resources").SelectMany(resources => GetPropertyValues(resources, kind)).SelectMany(GetElements)];
    }

    private void ScanResources(Pipeline pipeline, YamlNode node)
    {
        foreach (var container in GetResources(node, "containers"))
        {
            foreach (var image in GetPropertyValues(container, "image"))
            {
                pipeline.Yaml.ReportDockerImage(this, image);
            }
        }

        foreach (var repository in GetResources(node, "repositories"))
        {
            // name is the repository name (project/repository for Azure Repos, owner/repository for GitHub and Bitbucket), ref is refs/heads/<branch> or refs/tags/<tag>
            ReportResource(pipeline, repository, versionPropertyName: "ref", metadataPropertyNames: ["endpoint", "repository", "type"],
                static type => RepositoryTypes.Contains(type, StringComparer.OrdinalIgnoreCase) ? DependencyType.GitReference : null);
        }

        // https://learn.microsoft.com/en-us/azure/devops/pipelines/yaml-schema/resources-packages-package?view=azure-pipelines&WT.mc_id=DT-MVP-5003978
        foreach (var package in GetResources(node, "packages"))
        {
            // name is <repository>/<package> on GitHub Packages
            ReportResource(pipeline, package, versionPropertyName: "version", metadataPropertyNames: ["package", "connection", "type"],
                static type => type.ToUpperInvariant() switch
                {
                    "NPM" => DependencyType.Npm,
                    "NUGET" => DependencyType.NuGet,
                    _ => null,
                });
        }
    }

    /// <summary>Reports a repository or a package. Each branch of an expression can set another name, another version, or both.</summary>
    private void ReportResource(Pipeline pipeline, YamlNode resource, string versionPropertyName, ReadOnlySpan<string> metadataPropertyNames, Func<string, DependencyType?> getDependencyType)
    {
        // A version belongs to the closest name: the one of its branch, or the one of a parent
        var scopes = AzurePipelinesPropertyScope.Read(resource);
        var versionScopes = scopes
            .Where(scope => scope.GetOwnValue(versionPropertyName) is not null)
            .ToLookup(static scope => scope.FindDeclaringScope("name"));

        // The dependencies that share a value share its location, so that it follows its updates
        var versionLocations = new Dictionary<YamlNode, Location?>(ReferenceEqualityComparer.Instance);
        foreach (var nameScope in scopes)
        {
            var nameNode = nameScope.GetOwnValue("name");
            if (GetScalarValue(nameNode) is not { } name || (name.Length > 0 && HasOnlyExpressions(name)))
                continue;

            Location? nameLocation = null;

            // Without a version in its branch, a name uses the version of a parent
            var isVersionInherited = nameScope.GetOwnValue(versionPropertyName) is null && nameScope.FindDeclaringScope(versionPropertyName) is not null;
            var dependencyScopes = versionScopes[nameScope];
            if (isVersionInherited || !dependencyScopes.Any())
            {
                dependencyScopes = dependencyScopes.Prepend(nameScope);
            }

            foreach (var scope in dependencyScopes)
            {
                if (GetScalarValue(scope.GetValue("type")) is not { } typeName || getDependencyType(typeName) is not { } type)
                    continue;

                if (nameLocation is null)
                {
                    if (!pipeline.Yaml.TryMarkAsReported(nameNode))
                        break;

                    nameLocation = AzurePipelinesExpression.Contains(name) ? new NonUpdatableLocation(pipeline.Yaml.Context) : pipeline.Yaml.GetLocation(nameNode);
                }

                var version = scope.FindDeclaringScope(versionPropertyName)?.GetOwnValue(versionPropertyName);
                Location? versionLocation = null;
                if (version is not null && !versionLocations.TryGetValue(version, out versionLocation))
                {
                    versionLocation = pipeline.Yaml.GetLocation(version);
                    versionLocations.Add(version, versionLocation);
                }

                var metadata = new KeyValuePair<string, object?>[metadataPropertyNames.Length];
                for (var i = 0; i < metadata.Length; i++)
                {
                    metadata[i] = new(metadataPropertyNames[i], GetScalarValue(scope.GetValue(metadataPropertyNames[i])));
                }

                ReportDependency(pipeline, name, nameLocation, GetScalarValue(version), versionLocation, type, metadata);
            }
        }
    }

    private sealed record Pipeline(YamlFile Yaml, HashSet<string> ContainerAliases);
}
