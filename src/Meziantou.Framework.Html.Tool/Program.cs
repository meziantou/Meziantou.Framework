using System.CommandLine;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Meziantou.Framework.WebPlatform.Dom;

[assembly: InternalsVisibleTo("Meziantou.Framework.Html.Tool.Tests")]
[assembly: InternalsVisibleTo("Meziantou.Framework.Html.Tool.Fuzz")]

namespace Meziantou.Framework.Html.Tool;

internal static class Program
{
    private const string ResourceRootDirectoryDescription = "Root directory for glob pattern, and for the resources of the pages: root-relative URLs start from it, and files outside of it are ignored";

    private static readonly XPathExpression ResourceExpression = new XPathEvaluator().CreateExpression("//@src|//@href|//@poster");

    public static Task<int> Main(string[] args)
    {
        return MainImpl(args, configure: null);
    }

    internal static Task<int> MainImpl(string[] args, Action<InvocationConfiguration>? configure)
    {
        var rootCommand = new RootCommand();
        AddReplaceValueCommand(rootCommand);
        AddAppendVersionCommand(rootCommand);
        AddInlineResourcesCommand(rootCommand);
        var invocationConfiguration = new InvocationConfiguration();
        configure?.Invoke(invocationConfiguration);
        return rootCommand.Parse(args).InvokeAsync(invocationConfiguration);
    }

    private static void AddReplaceValueCommand(RootCommand rootCommand)
    {
        var command = new Command("replace-value")
        {
            Description = "Replace element/attribute values in an html file",
        };
        var fileOptions = new FileSelectionOptions(command, "Root directory for glob pattern");
        var xpathOption = new Option<string>("--xpath") { Required = true, Description = "XPath to the elements/attributes to replace" };
        var newValueOption = new Option<string>("--new-value") { Required = true, Description = "New value for the elements/attributes" };
        command.Options.Add(xpathOption);
        command.Options.Add(newValueOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var xpath = parseResult.GetRequiredValue(xpathOption);
            var newValue = parseResult.GetRequiredValue(newValueOption);

            XPathExpression expression;
            try
            {
                // The names and the type of the result are only checked when the expression is evaluated
                expression = new XPathEvaluator().CreateExpression(xpath);
                _ = HtmlFile.Parse([]).SelectNodes(expression).Count();
            }
            catch (Exception ex) when (ex is DomException or TypeErrorException)
            {
                await parseResult.InvocationConfiguration.Error.WriteLineAsync($"XPath expression '{xpath}' is invalid: {ex.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
                return 1;
            }

            return await fileOptions.UpdateFilesAsync(parseResult, UpdateFileAsync, cancellationToken).ConfigureAwait(false);

            async Task<int> UpdateFileAsync(SelectedFile file, CancellationToken cancellationToken)
            {
                var htmlFile = HtmlFile.Parse(await File.ReadAllBytesAsync(file.FullPath, cancellationToken).ConfigureAwait(false));
                var count = 0;
                foreach (var node in htmlFile.SelectNodes(expression))
                {
                    node.TextContent = newValue;
                    count++;
                }

                await SaveAsync(htmlFile, file, count, cancellationToken).ConfigureAwait(false);
                return count;
            }
        });

        rootCommand.Subcommands.Add(command);
    }

    private static void AddAppendVersionCommand(RootCommand rootCommand)
    {
        var command = new Command("append-version")
        {
            Description = "Append version to style / script URLs",
        };
        var fileOptions = new FileSelectionOptions(command, ResourceRootDirectoryDescription);

        command.SetAction((parseResult, cancellationToken) => fileOptions.UpdateFilesAsync(parseResult, UpdateFileAsync(parseResult.InvocationConfiguration.Error), cancellationToken));
        rootCommand.Subcommands.Add(command);

        static Func<SelectedFile, CancellationToken, Task<int>> UpdateFileAsync(TextWriter error)
        {
            return (file, cancellationToken) => UpdateResourcesAsync(file, error, _ => true, (htmlFile, attribute, url, path, content) =>
            {
#pragma warning disable CA1308 // Normalize strings to uppercase
                var hash = Convert.ToHexString(SHA512.HashData(content))[0..6].ToLowerInvariant();
#pragma warning restore CA1308
                attribute.Value = url.WithVersion(hash).ToString();
            }, cancellationToken);
        }
    }

    private static void AddInlineResourcesCommand(RootCommand rootCommand)
    {
        var command = new Command("inline-resources")
        {
            Description = "Inline scripts, styles, and images",
        };
        var fileOptions = new FileSelectionOptions(command, ResourceRootDirectoryDescription);
        var resourcePatternsOption = new Option<string[]>("--resource-patterns") { Required = true, AllowMultipleArgumentsPerToken = true, Arity = ArgumentArity.OneOrMore, Description = "Files to inline" };
        command.Options.Add(resourcePatternsOption);

        command.SetAction((parseResult, cancellationToken) => fileOptions.UpdateFilesAsync(parseResult, UpdateFileAsync(parseResult.InvocationConfiguration.Error), cancellationToken));
        rootCommand.Subcommands.Add(command);

        static Func<SelectedFile, CancellationToken, Task<int>> UpdateFileAsync(TextWriter error)
        {
            return (file, cancellationToken) => UpdateResourcesAsync(file, error, ResourceInliner.CanInline, (htmlFile, attribute, url, path, content) =>
            {
                ResourceInliner.Inline(attribute, path, content, url.Fragment, htmlFile.Encoding);
            }, cancellationToken);
        }
    }

    /// <summary>Calls <paramref name="update"/> for each attribute that references a local file.</summary>
    private static async Task<int> UpdateResourcesAsync(SelectedFile file, TextWriter error, Func<Attr, bool> canUpdate, Action<HtmlFile, Attr, ResourceUrl, FullPath, byte[]> update, CancellationToken cancellationToken)
    {
        var htmlFile = HtmlFile.Parse(await File.ReadAllBytesAsync(file.FullPath, cancellationToken).ConfigureAwait(false));
        var resolver = new LocalFileResolver(htmlFile, file.FullPath, file.RootDirectory);
        var count = 0;
        foreach (var attribute in htmlFile.SelectNodes(ResourceExpression).OfType<Attr>())
        {
            // The URL of a base element is not the one of a resource
            if (attribute.OwnerElement is HtmlBaseElement || !canUpdate(attribute))
                continue;

            var url = ResourceUrl.Parse(attribute.Value);
            switch (resolver.TryGetFile(url.Path, out var path))
            {
                case LocalFileResult.Found:
                    update(htmlFile, attribute, url, path, await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
                    count++;
                    break;

                case LocalFileResult.OutsideRootDirectory:
                    // The URL is not displayed: it is not trusted, and can contain line breaks and control characters
                    await error.WriteLineAsync($"The file '{path}' is ignored in '{file.DisplayPath}': it is not in the root directory '{file.RootDirectory}'".AsMemory(), cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        await SaveAsync(htmlFile, file, count, cancellationToken).ConfigureAwait(false);
        return count;
    }

    private static async Task SaveAsync(HtmlFile htmlFile, SelectedFile file, int updatedNodeCount, CancellationToken cancellationToken)
    {
        // The markup is written again as a whole, so a file without any change is not written
        if (updatedNodeCount > 0)
        {
            await File.WriteAllBytesAsync(file.FullPath, htmlFile.ToBytes(), cancellationToken).ConfigureAwait(false);
        }
    }
}
