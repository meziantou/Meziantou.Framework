using System.CommandLine;
using System.CommandLine.Parsing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meziantou.NET.Sdk;

[assembly: InternalsVisibleTo("Meziantou.Framework.NuGetPackageValidation.Tool.Tests")]

namespace Meziantou.Framework.NuGetPackageValidation.Tool;

internal static partial class Program
{
    private const string GitHubTokenEnvironmentVariable = "GH_TOKEN";

    /// <summary>The error code of a package whose validation throws an unexpected exception. The library uses the other codes.</summary>
    internal const int ValidationFailed = 3;

    private static readonly char[] ValueDelimiters = [',', ';'];

    public static Task<int> Main(string[] args)
    {
        return MainImpl(args, configure: null);
    }

    [SuppressMessage("Performance", "CA1869:Cache and reuse 'JsonSerializerOptions' instances", Justification = "Used only once")]
    internal static Task<int> MainImpl(string[] args, Action<InvocationConfiguration>? configure)
    {
        var rootCommand = new RootCommand(description: "Validate a NuGet package");
        var pathsArgument = new Argument<string[]>("package-path") { Arity = ArgumentArity.OneOrMore, Description = "Paths to the NuGet packages to validate" };
        var rulesOptions = new Option<NuGetPackageValidationRule[]?>("--rules") { CustomParser = ParseRuleValues, Description = GetRulesDescription() };
        var excludedRulesOptions = new Option<NuGetPackageValidationRule[]?>("--excluded-rules") { CustomParser = ParseRuleValues, Description = GetRulesDescription() };
        var excludedRuleIdsOptions = new Option<int[]?>("--excluded-rule-ids") { Description = "List of rule ids to exclude from analysis", CustomParser = ParseIntValues };
        var githubTokenOptions = new Option<string?>("--github-token") { Description = $"GitHub token to authenticate requests (default: the value of the {GitHubTokenEnvironmentVariable} environment variable)" };
        var onlyReportErrorsOptions = new Option<bool>("--only-report-errors") { Description = "Only report errors on the output" };
        var maxParallelismOptions = new Option<int?>("--max-parallelism") { Description = "Maximum number of packages to validate concurrently (default: number of processors)" };
        var maxSourceFilesPerAssemblyOptions = new Option<int?>("--max-source-files-per-assembly") { Description = "Maximum number of source files to download for each assembly to validate the symbols (default: all the files)" };
        maxSourceFilesPerAssemblyOptions.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int?>() is < 0)
            {
                result.AddError("--max-source-files-per-assembly must be greater than or equal to 0");
            }
        });
        maxParallelismOptions.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int?>() is <= 0)
            {
                result.AddError("--max-parallelism must be greater than 0");
            }
        });
        rootCommand.Arguments.Add(pathsArgument);
        rootCommand.Options.Add(rulesOptions);
        rootCommand.Options.Add(excludedRulesOptions);
        rootCommand.Options.Add(excludedRuleIdsOptions);
        rootCommand.Options.Add(githubTokenOptions);
        rootCommand.Options.Add(onlyReportErrorsOptions);
        rootCommand.Options.Add(maxParallelismOptions);
        rootCommand.Options.Add(maxSourceFilesPerAssemblyOptions);
        rootCommand.SetAction(async (parseResult, cancellationToken) =>
        {
            var paths = parseResult.GetValue(pathsArgument);
            if(paths is null)
            {
                await parseResult.InvocationConfiguration.Error.WriteLineAsync((pathsArgument.Name + " must be set").AsMemory(), cancellationToken).ConfigureAwait(false);
                return 1;
            }

            var onlyReportErrors = parseResult.GetValue(onlyReportErrorsOptions);
            var options = new NuGetPackageValidationOptions
            {
                MaxSourceFilesPerAssembly = parseResult.GetValue(maxSourceFilesPerAssemblyOptions),
            };

            var includedRules = parseResult.GetValue(rulesOptions);
            if (includedRules is null || includedRules.Length == 0)
            {
                foreach (var rule in NuGetPackageValidationRules.Default)
                {
                    options.Rules.Add(rule);
                }
            }
            else
            {
                foreach (var rule in includedRules)
                {
                    options.Rules.Add(rule);
                }
            }

            var excludedRules = parseResult.GetValue(excludedRulesOptions);
            if (excludedRules is not null && excludedRules.Length > 0)
            {
                foreach (var excludedRule in excludedRules)
                {
                    options.Rules.Remove(excludedRule);
                }
            }

            var excludedRuleIds = parseResult.GetValue(excludedRuleIdsOptions);
            if (excludedRuleIds is not null && excludedRuleIds.Length > 0)
            {
                foreach (var excludedRuleId in excludedRuleIds)
                {
                    options.ExcludedRuleIds.Add(excludedRuleId);
                }
            }

            var githubToken = GetGitHubToken(parseResult.GetValue(githubTokenOptions), Environment.GetEnvironmentVariable(GitHubTokenEnvironmentVariable));
            using var githubHttpClient = githubToken is null ? null : new HttpClient(new GitHubTokenHandler(githubToken, SharedHttpClient.InstanceWithAutoRedirect));
            options.HttpClient = githubHttpClient;

            // FullPath knows whether the file system is case-sensitive, a plain string comparison does not
            var packagePaths = paths.Select(path => FullPath.FromPath(path)).Distinct().ToArray();
            var packageResults = new NuGetPackageValidationResult[packagePaths.Length];
            var parallelOptions = new ParallelOptions { CancellationToken = cancellationToken };
            if (parseResult.GetValue(maxParallelismOptions) is { } maxParallelism)
            {
                parallelOptions.MaxDegreeOfParallelism = maxParallelism;
            }

            await Parallel.ForEachAsync(Enumerable.Range(0, packagePaths.Length), parallelOptions, async (index, cancellationToken) =>
            {
                packageResults[index] = await ValidatePackageAsync(packagePaths[index], options, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);

            // Report packages in the order they were provided, whatever the order in which their validation completed
            var reportedResults = new Dictionary<string, NuGetPackageValidationResult>(capacity: packagePaths.Length, StringComparer.Ordinal);
            for (var i = 0; i < packagePaths.Length; i++)
            {
                if (!packageResults[i].IsValid || !onlyReportErrors)
                {
                    reportedResults.Add(packagePaths[i], packageResults[i]);
                }
            }

            var result = new Result(reportedResults);

            var jsonOptions = new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                RespectNullableAnnotations = true,
                RespectRequiredConstructorParameters = true,
                TypeInfoResolver = ResultContext.Default,
                WriteIndented = true,
            };
            var json = JsonSerializer.Serialize(result, jsonOptions);
            await parseResult.InvocationConfiguration.Output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (!result.IsValid)
            {
                return 1;
            }

            return 0;
        });

        var invocationConfiguration = new InvocationConfiguration();
        configure?.Invoke(invocationConfiguration);
        return rootCommand.Parse(args).InvokeAsync(invocationConfiguration);
    }

    /// <summary>Validates a package, and reports an unexpected exception as an error of this package, so that the results of
    /// the other packages are not lost.</summary>
    internal static async Task<NuGetPackageValidationResult> ValidatePackageAsync(FullPath packagePath, NuGetPackageValidationOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return await NuGetPackageValidator.ValidateAsync(packagePath, options, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (options.ExcludedRuleIds.Contains(ValidationFailed))
                return new NuGetPackageValidationResult([]);

            return new NuGetPackageValidationResult([new NuGetPackageValidationError(ValidationFailed, $"Cannot validate the package '{packagePath}': {ex.Message}", helpText: null)]);
        }
    }

    /// <summary>Gets the token to send to GitHub, or <see langword="null"/> when there is none. The arguments of a process are visible to the
    /// other users of the machine, not its environment variables, so both can set the token.</summary>
    internal static string? GetGitHubToken(string? optionValue, string? environmentValue)
    {
        if (!string.IsNullOrWhiteSpace(optionValue))
            return optionValue.Trim();

        return string.IsNullOrWhiteSpace(environmentValue) ? null : environmentValue.Trim();
    }

    /// <summary>Indicates whether the GitHub token can be sent to the URL: only to GitHub, and only over an encrypted connection.
    /// The package that is validated chooses the URL.</summary>
    internal static bool CanSendGitHubToken(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps && IsGitHubRawHost(uri.Host);
    }

    /// <summary>Checks the host is raw.githubusercontent.com or one of its subdomains. A plain EndsWith would also
    /// match a host such as "notraw.githubusercontent.com".</summary>
    internal static bool IsGitHubRawHost(string host)
    {
        const string GitHubRawHost = "raw.githubusercontent.com";

        return string.Equals(host, GitHubRawHost, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + GitHubRawHost, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetRulesDescription()
    {
        return "Available rules: " + string.Join(", ", typeof(NuGetPackageValidationRules).GetMembers(BindingFlags.Public | BindingFlags.Static)
            .OfType<PropertyInfo>()
            .Where(m => m.CanRead && m.PropertyType == typeof(NuGetPackageValidationRule))
            .Select(m => m.Name));
    }

    private static NuGetPackageValidationRule[]? ParseRuleValues(ArgumentResult result)
    {
        var rules = new List<NuGetPackageValidationRule>();
        foreach (var token in result.Tokens)
        {
            if (string.IsNullOrEmpty(token.Value))
                continue;

            foreach (var ruleName in token.Value.Split(ValueDelimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (string.Equals(ruleName, "default", StringComparison.OrdinalIgnoreCase))
                {
                    rules.AddRange(NuGetPackageValidationRules.Default);
                    continue;
                }

                var members = typeof(NuGetPackageValidationRules).GetMember(ruleName, BindingFlags.Public | BindingFlags.Static);
                if (members is null || members.Length != 1)
                {
                    result.AddError($"Invalid rule '{ruleName}'");
                    return null;
                }

                if (members[0] is not PropertyInfo property)
                {
                    result.AddError($"Invalid rule '{ruleName}'");
                    return null;
                }

                rules.Add((NuGetPackageValidationRule)property.GetValue(obj: null)!);
            }
        }

        return rules.Distinct().ToArray();
    }

    private static int[]? ParseIntValues(ArgumentResult result)
    {
        var resultValue = new List<int>();
        foreach (var token in result.Tokens)
        {
            if (string.IsNullOrEmpty(token.Value))
                continue;

            foreach (var value in token.Value.Split(ValueDelimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedValue))
                {
                    result.AddError($"Invalid value '{value}'");
                    return null;
                }

                resultValue.Add(parsedValue);
            }
        }

        return resultValue.ToArray();
    }

    private sealed class Result(Dictionary<string, NuGetPackageValidationResult> packages)
    {
        public bool IsValid => Packages.All(p => p.Value.IsValid);

        public Dictionary<string, NuGetPackageValidationResult> Packages { get; } = packages ?? throw new ArgumentNullException(nameof(packages));
    }

    [JsonSourceGenerationOptions(
       GenerationMode = JsonSourceGenerationMode.Serialization | JsonSourceGenerationMode.Metadata,
       WriteIndented = true,
       DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
       RespectNullableAnnotations = true,
       RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(Result))]
    private sealed partial class ResultContext : JsonSerializerContext
    {
    }
}