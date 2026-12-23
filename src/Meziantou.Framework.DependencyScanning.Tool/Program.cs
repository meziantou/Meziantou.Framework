using System.Collections.Concurrent;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Meziantou.Framework;
using Meziantou.Framework.Globbing;

[assembly: InternalsVisibleTo("Meziantou.Framework.DependencyScanning.Tool.Fuzz")]
[assembly: InternalsVisibleTo("Meziantou.Framework.DependencyScanning.Tool.Tests")]

namespace Meziantou.Framework.DependencyScanning.Tool;

internal static class Program
{
    // Without MatchLeadingDot a '**/*' pattern skips every path segment starting with a dot, which hides
    // .github/workflows and .config from the scan entirely.
    private const GlobOptions DefaultGlobOptions = GlobOptions.MatchLeadingDot;

    private static readonly Glob[] DefaultGlobs =
    [
        Glob.Parse("**/*", GlobDialect.Standard, DefaultGlobOptions),
        Glob.Parse("!**/node_modules/**/*", GlobDialect.Standard, DefaultGlobOptions),
        Glob.Parse("!**/.playwright/package/**/*", GlobDialect.Standard, DefaultGlobOptions),
    ];

    private static readonly char[] DependencyTypeDelimiters = [',', ';', ' '];
    private static readonly JsonSerializerOptions ListJsonSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
    };

    private enum OutputFormat
    {
        Text,
        Json,
    }

    public static Task<int> Main(string[] args)
    {
        return MainImpl(args, configure: null);
    }

    internal static Task<int> MainImpl(string[] args, Action<InvocationConfiguration>? configure, UpdaterServices? services = null)
    {
        var rootCommand = new RootCommand(description: "List and update dependencies detected in a folder.");
        AddUpdateCommand(rootCommand, services);
        AddListCommand(rootCommand, services);
        var invocationConfiguration = new InvocationConfiguration();
        configure?.Invoke(invocationConfiguration);
        return rootCommand.Parse(args).InvokeAsync(invocationConfiguration);
    }

    private static void AddUpdateCommand(RootCommand rootCommand, UpdaterServices? services)
    {
        var rootDirectoryOption = CreateRootDirectoryOption();
        var filesOption = CreateFilesOption();
        var dependencyTypesOption = CreateDependencyTypesOption();
        var excludeGitIgnoredFilesOption = CreateExcludeGitIgnoredFilesOption();
        var updateLockFilesOption = new Option<bool>("--update-lock-files") { Description = "Update lock files when dependencies are updated. Runs 'dotnet restore' and 'npm install', which execute MSBuild targets and npm install scripts from the scanned repository, and 'gh actions-lock' for the GitHub Actions lock file. Only use it on repositories you trust." };
        var minimumAgeOption = CreateMinimumAgeOption();
        var allowedVariablesOption = CreateAllowedVariablesOption();

        var updateCommand = new Command("update")
        {
            Description = "Update dependencies",
        };
        updateCommand.Options.Add(rootDirectoryOption);
        updateCommand.Options.Add(filesOption);
        updateCommand.Options.Add(dependencyTypesOption);
        updateCommand.Options.Add(excludeGitIgnoredFilesOption);
        updateCommand.Options.Add(updateLockFilesOption);
        updateCommand.Options.Add(minimumAgeOption);
        updateCommand.Options.Add(allowedVariablesOption);

        updateCommand.SetAction((parseResult, cancellationToken) =>
        {
            return UpdateAsync(
                parseResult.GetValue(rootDirectoryOption),
                parseResult.GetValue(filesOption),
                parseResult.GetValue(dependencyTypesOption),
                parseResult.GetValue(excludeGitIgnoredFilesOption),
                parseResult.GetValue(updateLockFilesOption),
                parseResult.GetValue(minimumAgeOption),
                parseResult.GetValue(allowedVariablesOption),
                parseResult.InvocationConfiguration.Output,
                parseResult.InvocationConfiguration.Error,
                services,
                cancellationToken);
        });

        rootCommand.Subcommands.Add(updateCommand);
    }

    private static void AddListCommand(RootCommand rootCommand, UpdaterServices? services)
    {
        var rootDirectoryOption = CreateRootDirectoryOption();
        var filesOption = CreateFilesOption();
        var dependencyTypesOption = CreateDependencyTypesOption();
        var excludeGitIgnoredFilesOption = CreateExcludeGitIgnoredFilesOption();
        var upgradableOption = new Option<bool>("--upgradable") { Description = "Only list dependencies that can be upgraded" };
        var minimumAgeOption = CreateMinimumAgeOption();
        var allowedVariablesOption = CreateAllowedVariablesOption();
        var formatOption = new Option<OutputFormat>("--format")
        {
            Description = $"Output format. Available values: {nameof(OutputFormat.Text)}, {nameof(OutputFormat.Json)}",
        };

        var listCommand = new Command("list")
        {
            Description = "List dependencies",
        };
        listCommand.Options.Add(rootDirectoryOption);
        listCommand.Options.Add(filesOption);
        listCommand.Options.Add(dependencyTypesOption);
        listCommand.Options.Add(excludeGitIgnoredFilesOption);
        listCommand.Options.Add(upgradableOption);
        listCommand.Options.Add(minimumAgeOption);
        listCommand.Options.Add(allowedVariablesOption);
        listCommand.Options.Add(formatOption);

        listCommand.SetAction((parseResult, cancellationToken) =>
        {
            return ListAsync(
                parseResult.GetValue(rootDirectoryOption),
                parseResult.GetValue(filesOption),
                parseResult.GetValue(dependencyTypesOption),
                parseResult.GetValue(excludeGitIgnoredFilesOption),
                parseResult.GetValue(upgradableOption),
                parseResult.GetValue(minimumAgeOption),
                parseResult.GetValue(allowedVariablesOption),
                parseResult.GetValue(formatOption),
                parseResult.InvocationConfiguration.Output,
                parseResult.InvocationConfiguration.Error,
                services,
                cancellationToken);
        });

        rootCommand.Subcommands.Add(listCommand);
    }

    private static Option<int> CreateMinimumAgeOption()
    {
        var option = new Option<int>("--minimum-age")
        {
            Description = "Minimum age in days for package versions to consider for update (default: 7). Use 0 or negative to disable filtering. Versions whose publication date is unknown are skipped, except for Docker images as registries don't expose publication dates at all.",
            DefaultValueFactory = _ => 7,
        };
        option.Validators.Add(static result =>
        {
            // GetValueOrDefault throws when the value is not a number, which the parser reports itself
            if (result.Tokens is [var token] && int.TryParse(token.Value, CultureInfo.InvariantCulture, out var minimumAge) && minimumAge > TimeSpan.MaxValue.Days)
            {
                result.AddError(string.Create(CultureInfo.InvariantCulture, $"The minimum age must be at most {TimeSpan.MaxValue.Days} days"));
            }
        });

        return option;
    }

    private static Option<string[]?> CreateAllowedVariablesOption() => new(ConfigurationFilePolicy.OptionName)
    {
        Description = "Names of the environment variables that the nuget.config and .npmrc files of the repository can use, such as the token of a private feed. These files also choose the servers that receive the values, so only use it on repositories you trust. By default, they cannot use any variable.",
        AllowMultipleArgumentsPerToken = true,
    };

    private static Option<string?> CreateRootDirectoryOption()
    {
        var option = new Option<string?>("--directory") { Description = "Root directory" };
        option.Validators.Add(static result =>
        {
            if (result.GetValueOrDefault<string?>() is { Length: > 0 } directory && !Directory.Exists(directory))
            {
                result.AddError($"The directory '{directory}' does not exist");
            }
        });

        return option;
    }

    private static Option<string[]?> CreateFilesOption() => new("--files") { Description = "Glob patterns to find files to scan. When all the patterns are exclusions, they apply to the default files" };

    private static Option<DependencyType[]?> CreateDependencyTypesOption() => new("--dependency-type")
    {
        Description = $"Dependency types to include. Available values: {string.Join(", ", Enum.GetNames<DependencyType>())}",
        CustomParser = ParseDependencyTypes,
        AllowMultipleArgumentsPerToken = true,
    };

    private static Option<bool> CreateExcludeGitIgnoredFilesOption() => new("--exclude-git-ignored-files") { Description = "Exclude the files and the folders ignored by the .gitignore files and the .git/info/exclude file of the repository" };

    private static DependencyType[]? ParseDependencyTypes(ArgumentResult result)
    {
        var values = new List<DependencyType>();
        foreach (var token in result.Tokens)
        {
            if (string.IsNullOrWhiteSpace(token.Value))
                continue;

            foreach (var value in token.Value.Split(DependencyTypeDelimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // Enum.TryParse also accepts any number
                if (!Enum.GetNames<DependencyType>().Contains(value, StringComparer.OrdinalIgnoreCase) || !Enum.TryParse(value, ignoreCase: true, out DependencyType dependencyType))
                {
                    result.AddError($"Invalid dependency type '{value}'");
                    return null;
                }

                values.Add(dependencyType);
            }
        }

        return [.. values.Distinct()];
    }

    private static async Task<int> UpdateAsync(string? rootDirectory, string[]? filePatterns, DependencyType[]? dependencyTypes, bool excludeGitIgnoredFiles, bool updateLockFiles, int minimumAge, string[]? allowedVariables, TextWriter output, TextWriter error, UpdaterServices? services, CancellationToken cancellationToken)
    {
        var globs = CreateGlobs(filePatterns, error);
        if (globs is null)
        {
            return 1;
        }

        var rootPath = string.IsNullOrEmpty(rootDirectory) ? FullPath.CurrentDirectory() : FullPath.FromPath(rootDirectory);
        var repositoryRoot = GetRepositoryRoot(rootPath);
        var context = CreateContext(repositoryRoot, minimumAge, allowedVariables, error, services);
        var dependencyTypeSet = dependencyTypes is { Length: > 0 } ? dependencyTypes.ToHashSet() : null;

        if (dependencyTypeSet is not null)
        {
            output.WriteLine("Updating: " + string.Join(',', dependencyTypeSet.OrderBy(value => value)));
        }

        WriteSearchScope(output, globs);
        var dependencies = await ScanDependenciesAsync(rootPath, globs, excludeGitIgnoredFiles, context.Diagnostics, cancellationToken).ConfigureAwait(false);
        var filteredDependencies = FilterDependencies(dependencies, dependencyTypeSet);
        WriteDependenciesAsText(output, filteredDependencies);

        var updaters = CreatePackageUpdaters(context);

        var updatedDependencies = new ConcurrentQueue<Dependency>();

        // Dependencies that use the same property share its location: the first update sets the version of all of them
        var updatedLocations = new ConcurrentDictionary<Location, bool>(ReferenceEqualityComparer.Instance);
        var updatableDependencies = filteredDependencies.Where(static dependency => dependency.VersionLocation?.IsUpdatable is true);
        await Parallel.ForEachAsync(
            updatableDependencies,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 1 },
            async (dependency, localCancellationToken) =>
            {
                if (dependencyTypeSet is not null && !dependencyTypeSet.Contains(dependency.Type))
                    return;

                if (dependency.VersionLocation is { } versionLocation && updatedLocations.ContainsKey(versionLocation))
                    return;

                string? updatedVersion;
                try
                {
                    updatedVersion = await UpdateDependencyAsync(updaters, dependency, localCancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (localCancellationToken.IsCancellationRequested)
                {
                    throw;
                }
#pragma warning disable CA1031 // One unreachable registry must not abort the whole run
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    context.Diagnostics.ReportFailure($"Unable to update {dependency}: {ex.Message}");
                    return;
                }

                if (updatedVersion is not null)
                {
                    updatedLocations.TryAdd(dependency.VersionLocation!, value: true);
                    output.WriteLine($"Updated {dependency} -> {updatedVersion}");
                    updatedDependencies.Enqueue(dependency);
                }
            }).ConfigureAwait(false);

        // Snapshot once: every updater enumerates this, and some of them more than once
        var updated = updatedDependencies.ToArray();

        if (updateLockFiles)
        {
            foreach (var updater in updaters)
            {
                try
                {
                    await updater.UpdateLockFileAsync(rootPath, repositoryRoot, updated, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
#pragma warning disable CA1031 // A failing lock file must not hide the updates that succeeded
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    context.Diagnostics.ReportFailure($"Unable to update lock files: {ex.Message}");
                }
            }
        }

        var failureCount = context.Diagnostics.FailureCount;
        output.WriteLine(failureCount is 0
            ? $"{updated.Length} dependencies updated"
            : $"{updated.Length} dependencies updated, {failureCount} failed");

        return failureCount is 0 ? 0 : 1;
    }

    private static async Task<string?> UpdateDependencyAsync(PackageUpdater[] updaters, Dependency dependency, CancellationToken cancellationToken)
    {
        foreach (var updater in updaters)
        {
            var updatedVersion = await updater.UpdateAsync(dependency, cancellationToken).ConfigureAwait(false);
            if (updatedVersion is not null)
                return updatedVersion;
        }

        return null;
    }

    private static async Task<int> ListAsync(string? rootDirectory, string[]? filePatterns, DependencyType[]? dependencyTypes, bool excludeGitIgnoredFiles, bool upgradable, int minimumAge, string[]? allowedVariables, OutputFormat format, TextWriter output, TextWriter error, UpdaterServices? services, CancellationToken cancellationToken)
    {
        var globs = CreateGlobs(filePatterns, error);
        if (globs is null)
        {
            return 1;
        }

        var rootPath = string.IsNullOrEmpty(rootDirectory) ? FullPath.CurrentDirectory() : FullPath.FromPath(rootDirectory);
        var repositoryRoot = GetRepositoryRoot(rootPath);
        var context = CreateContext(repositoryRoot, minimumAge, allowedVariables, error, services);
        var dependencyTypeSet = dependencyTypes is { Length: > 0 } ? dependencyTypes.ToHashSet() : null;
        var dependencies = await ScanDependenciesAsync(rootPath, globs, excludeGitIgnoredFiles, context.Diagnostics, cancellationToken).ConfigureAwait(false);
        var filteredDependencies = FilterDependencies(dependencies, dependencyTypeSet);
        if (upgradable)
        {
            filteredDependencies = await FilterUpgradableDependenciesAsync(filteredDependencies, context, cancellationToken).ConfigureAwait(false);
        }

        if (format is OutputFormat.Json)
        {
            WriteDependenciesAsJson(output, filteredDependencies);
        }
        else
        {
            WriteSearchScope(output, globs);
            WriteDependenciesAsText(output, filteredDependencies);
        }

        // The list is not complete when a file cannot be scanned or a dependency cannot be checked
        return context.Diagnostics.FailureCount is 0 ? 0 : 1;
    }

    /// <summary>Gets the root of the Git repository that contains the scanned folder, or the scanned folder when there is none.</summary>
    internal static FullPath GetRepositoryRoot(FullPath rootPath) => rootPath.TryFindGitRepositoryRoot(out var repositoryRoot) ? repositoryRoot : rootPath;

    private static UpdaterContext CreateContext(FullPath repositoryRoot, int minimumAge, string[]? allowedVariables, TextWriter error, UpdaterServices? services)
    {
        return new UpdaterContext(new CommandDiagnostics(error), services)
        {
            MinimumAge = minimumAge,
            ConfigurationFilePolicy = new ConfigurationFilePolicy(repositoryRoot, allowedVariables ?? []),
        };
    }

    private static PackageUpdater[] CreatePackageUpdaters(UpdaterContext context)
    {
        return
        [
            new GitHubActionsUpdater(context),
            new DockerPackageUpdater(context),
            new NpmPackageUpdater(context),
            new NuGetPackageUpdater(context),
            new DotNetSdkUpdater(context),
        ];
    }

    private static async Task<Dependency[]> FilterUpgradableDependenciesAsync(Dependency[] dependencies, UpdaterContext context, CancellationToken cancellationToken)
    {
        // Must match what 'update' would do, otherwise a version too recent to be applied is still listed
        var updaters = CreatePackageUpdaters(context);
        var upgradableDependencies = new ConcurrentQueue<Dependency>();
        await Parallel.ForEachAsync(
            dependencies.Where(static dependency => dependency.VersionLocation?.IsUpdatable is true),
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 1 },
            async (dependency, localCancellationToken) =>
            {
                try
                {
                    foreach (var updater in updaters)
                    {
                        if (await updater.GetUpdatedVersionAsync(dependency, localCancellationToken).ConfigureAwait(false) is not null)
                        {
                            upgradableDependencies.Enqueue(dependency);
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) when (localCancellationToken.IsCancellationRequested)
                {
                    throw;
                }
#pragma warning disable CA1031 // One unreachable registry must not abort the whole listing
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    context.Diagnostics.ReportFailure($"Unable to check {dependency}: {ex.Message}");
                }
            }).ConfigureAwait(false);

        // Set lookup keeps the original order without the O(n*m) scan ConcurrentBag.Contains did, which also
        // locked every thread-local list on each probe. Dependency has reference equality, as it did before.
        var upgradable = new HashSet<Dependency>(upgradableDependencies);
        return dependencies.Where(upgradable.Contains).ToArray();
    }

    private static Dependency[] FilterDependencies(Dependency[] dependencies, HashSet<DependencyType>? dependencyTypeSet)
    {
        if (dependencyTypeSet is null)
            return dependencies;

        return dependencies.Where(dependency => dependencyTypeSet.Contains(dependency.Type)).ToArray();
    }

    private static async Task<Dependency[]> ScanDependenciesAsync(FullPath rootPath, GlobCollection globs, bool excludeGitIgnoredFiles, CommandDiagnostics diagnostics, CancellationToken cancellationToken)
    {
        var options = new ScannerOptions
        {
            RecurseSubdirectories = true,
            ExcludeGitIgnoredFiles = excludeGitIgnoredFiles,
            ShouldScanFilePredicate = globs.IsMatch,
            ShouldRecursePredicate = globs.IsPartialMatch,
            OnFileScanFailed = (filePath, exception) => diagnostics.ReportFailure($"Unable to scan '{filePath}': {exception.Message}"),
        };

        return (await DependencyScanner.ScanDirectoryAsync(rootPath, options, cancellationToken).ConfigureAwait(false))
            .OrderBy(dep => dep.Type)
            .ThenBy(dep => dep.Name, StringComparer.Ordinal)
            .ThenBy(dep => dep.Version, StringComparer.Ordinal)
            .ToArray();
    }

    private static void WriteSearchScope(TextWriter output, GlobCollection globs)
    {
        output.WriteLine("Searching in:");
        foreach (var glob in globs)
        {
            output.WriteLine("- " + glob);
        }
    }

    private static void WriteDependenciesAsText(TextWriter output, Dependency[] dependencies)
    {
        output.WriteLine($"{dependencies.Length} dependencies found");
        foreach (var dependency in dependencies)
        {
            output.WriteLine("- " + dependency);
        }
    }

    private static void WriteDependenciesAsJson(TextWriter output, IEnumerable<Dependency> dependencies)
    {
        var serializedDependencies = dependencies.Select(static dependency =>
        {
            var location = dependency.VersionLocation ?? dependency.NameLocation;
            return new DependencyOutput(
                Type: dependency.Type.ToString(),
                Name: dependency.Name,
                Version: dependency.Version,
                FilePath: location?.FilePath,
                IsUpdatable: dependency.VersionLocation?.IsUpdatable is true);
        });
        output.WriteLine(JsonSerializer.Serialize(serializedDependencies, ListJsonSerializerOptions));
    }

    private static GlobCollection? CreateGlobs(string[]? patterns, TextWriter error)
    {
        var parsedPatterns = new List<Glob>();
        foreach (var pattern in patterns ?? [])
        {
            if (string.IsNullOrWhiteSpace(pattern))
                continue;

            if (!Glob.TryParse(pattern, GlobDialect.Standard, GlobOptions.IgnoreCase | GlobOptions.MatchLeadingDot, out var parsedPattern))
            {
                error.WriteLine($"Glob pattern '{pattern}' is invalid");
                return null;
            }

            parsedPatterns.Add(parsedPattern);
        }

        // A list of exclusions alone would not match any file
        if (!parsedPatterns.Exists(static pattern => pattern.Mode is GlobMode.Include))
            return new GlobCollection([.. DefaultGlobs, .. parsedPatterns]);

        return new GlobCollection([.. parsedPatterns]);
    }

    private sealed record DependencyOutput(string Type, string? Name, string? Version, string? FilePath, bool IsUpdatable);
}
