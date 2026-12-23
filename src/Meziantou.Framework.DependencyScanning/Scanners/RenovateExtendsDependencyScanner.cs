using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.DependencyScanning.Internals;

namespace Meziantou.Framework.DependencyScanning.Scanners;

/// <summary>
/// Scans Renovate configuration files for extends references to shared configuration presets.
/// <c>.json5</c> and <c>.jsonc</c> files are read as JSON with comments and trailing commas; JSON5-only syntax such as unquoted property names or single-quoted strings is not supported, and such files are reported as not valid.
/// </summary>
public sealed class RenovateExtendsDependencyScanner : DependencyScanner
{
    private static readonly string[] PotentialRenovateFiles =
    [
        "renovate.json",
        "renovate.jsonc",
        "renovate.json5",
        ".renovaterc",
        ".renovaterc.json",
        ".renovaterc.jsonc",
        ".renovaterc.json5",
        "renovaterc",
        "renovaterc.json",
        "renovaterc.json5",
    ];

    protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.RenovateConfiguration];

    protected override bool ShouldScanFileCore(CandidateFileContext context)
    {
        return IsInExpectedDirectory(context) && MatchFileName(context);

        static bool MatchFileName(CandidateFileContext context)
        {
            foreach (var file in PotentialRenovateFiles)
            {
                if (context.HasFileName(file, ignoreCase: false))
                    return true;
            }

            return false;
        }

        static bool IsInExpectedDirectory(CandidateFileContext context)
        {
            return context.IsInRepositoryDirectory("") || context.IsInRepositoryDirectory(".github") || context.IsInRepositoryDirectory(".gitlab");
        }
    }

    public override async ValueTask ScanAsync(ScanFileContext context)
    {
        try
        {
            var doc = await JsonNodeDocument.ParseAsync(context.Content, context.CancellationToken).ConfigureAwait(false);
            if (doc.GetRootObject() is not JsonObject root)
                return;

            HandleExtendableElement(context, root);
            if (JsonNodeDocument.TryGetArray(root, "packageRules", out var packageRules))
            {
                foreach (var rule in JsonNodeDocument.GetArray(packageRules))
                {
                    HandleExtendableElement(context, rule);
                }
            }
        }
        catch (JsonException ex)
        {
            context.ReportInvalidFile(ex);
        }
    }

    private void HandleExtendableElement(ScanFileContext context, JsonNode? token)
    {
        if (token is JsonObject obj && JsonNodeDocument.TryGetArray(obj, "extends", out var extends))
        {
            foreach (var item in JsonNodeDocument.GetArray(extends))
            {
                if (item is null || !JsonNodeDocument.TryGetString(item, out var value))
                    continue;

                if (!string.IsNullOrEmpty(value))
                {
                    var itemPath = JsonNodeDocument.GetPath(item);

                    // parse name#ref(parameters)
                    var parametersIndex = value.IndexOf('(', StringComparison.Ordinal);
                    var presetLength = parametersIndex < 0 ? value.Length : parametersIndex;
                    var hashIndex = value.AsSpan(0, presetLength).IndexOf('#');
                    if (hashIndex >= 0)
                    {
                        var name = value[..hashIndex];
                        var version = value[(hashIndex + 1)..presetLength];
                        context.ReportDependency(
                            this,
                            name: name,
                            version: version,
                            type: DependencyType.RenovateConfiguration,
                            nameLocation: new JsonLocation(context, itemPath, 0, name.Length),
                            versionLocation: new JsonLocation(context, itemPath, hashIndex + 1, version.Length));
                    }
                    else
                    {
                        context.ReportDependency(
                            this,
                            name: value,
                            version: null,
                            type: DependencyType.RenovateConfiguration,
                            nameLocation: new JsonLocation(context, itemPath),
                            versionLocation: null);
                    }
                }
            }
        }
    }
}
