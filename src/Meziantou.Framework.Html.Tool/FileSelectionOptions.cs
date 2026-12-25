using System.CommandLine;
using Meziantou.Framework.Globbing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.Html.Tool;

/// <summary>The options that select the files to update.</summary>
internal sealed class FileSelectionOptions
{
    private const int ErrorExitCode = 1;

    private readonly Option<string> _singleFile = new("--single-file") { Required = false, Description = "Path of the file to update" };
    private readonly Option<string> _filePattern = new("--file-pattern") { Required = false, Description = "Glob pattern to find files to update" };
    private readonly Option<string> _rootDirectory;

    public FileSelectionOptions(Command command, string rootDirectoryDescription)
    {
        _rootDirectory = new("--root-directory") { Required = false, Description = rootDirectoryDescription };
        command.Options.Add(_singleFile);
        command.Options.Add(_filePattern);
        command.Options.Add(_rootDirectory);
    }

    /// <summary>Updates the selected files. An error on a file does not prevent the update of the next ones.</summary>
    /// <param name="parseResult">The command line.</param>
    /// <param name="updateFile">Updates a file, and returns the number of updated nodes.</param>
    /// <param name="cancellationToken">A token to cancel the update.</param>
    /// <returns>The exit code of the command.</returns>
    public async Task<int> UpdateFilesAsync(ParseResult parseResult, Func<SelectedFile, CancellationToken, Task<int>> updateFile, CancellationToken cancellationToken)
    {
        var output = parseResult.InvocationConfiguration.Output;
        var error = parseResult.InvocationConfiguration.Error;

        List<SelectedFile> files;
        try
        {
            files = GetFiles(parseResult);
        }
        catch (Exception ex) when (IsUserError(ex))
        {
            await error.WriteLineAsync(ex.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
            return ErrorExitCode;
        }

        var exitCode = 0;
        foreach (var file in files)
        {
            try
            {
                var count = await updateFile(file, cancellationToken).ConfigureAwait(false);
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Updated {count} nodes in '{file.DisplayPath}'").AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsUserError(ex))
            {
                await error.WriteLineAsync($"Cannot update '{file.DisplayPath}': {ex.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
                exitCode = ErrorExitCode;
            }
        }

        return exitCode;
    }

    private List<SelectedFile> GetFiles(ParseResult parseResult)
    {
        var singleFile = parseResult.GetValue(_singleFile);
        var filePattern = parseResult.GetValue(_filePattern);
        var rootDirectory = parseResult.GetValue(_rootDirectory);

        if (!string.IsNullOrEmpty(rootDirectory) && !Directory.Exists(rootDirectory))
            throw new HtmlToolException($"The root directory '{rootDirectory}' does not exist");

        var files = new List<SelectedFile>();
        if (!string.IsNullOrEmpty(singleFile))
        {
            if (!File.Exists(singleFile))
                throw new HtmlToolException($"The file '{singleFile}' does not exist");

            var path = FullPath.FromPath(singleFile);
            files.Add(new(singleFile, path, string.IsNullOrEmpty(rootDirectory) ? path.Parent : FullPath.FromPath(rootDirectory)));
        }

        if (!string.IsNullOrEmpty(filePattern))
        {
            if (!Glob.TryParse(filePattern, GlobDialect.Standard, GlobOptions.None, out var glob))
                throw new HtmlToolException($"Glob pattern '{filePattern}' is invalid");

            var directory = string.IsNullOrEmpty(rootDirectory) ? Environment.CurrentDirectory : rootDirectory;
            files.AddRange(glob.EnumerateFiles(directory).Select(file => new SelectedFile(file, FullPath.FromPath(file), FullPath.FromPath(directory))));
        }

        return files;
    }

    private static bool IsUserError(Exception exception) => exception is HtmlToolException or IOException or UnauthorizedAccessException or DomException;
}
