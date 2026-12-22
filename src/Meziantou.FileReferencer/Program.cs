using System.CommandLine;
using Meziantou.FileReferencer;
using Meziantou.Framework;
using Meziantou.Framework.Globbing;

var pathsArgument = new Argument<string[]>("path")
{
    Description = "The file or folder to update",
    Arity = ArgumentArity.OneOrMore,
};
var recurseOption = new Option<bool>("--recurse")
{
    Description = "Recurse into subfolders",
    DefaultValueFactory = _ => true,
};
var endOfLineOption = new Option<EndOfLineOption>("--end-of-line")
{
    Description = "Update end of line characters in the remote file. Allowed value: as-is, auto, cr, lf, crlf",
    HelpName = "as-is|auto|cr|lf|crlf",
    DefaultValueFactory = _ => EndOfLineOption.Auto,
    CustomParser = result =>
    {
        var value = result.Tokens.Single().Value;
        if (!EndOfLineOptionParser.TryParse(value, out var option))
        {
            result.AddError($"Invalid value '{value}' for the option '--end-of-line'. Expected {EndOfLineOptionParser.ExpectedValues}.");
        }

        return option;
    },
};
var checkOption = new Option<bool>("--check")
{
    Description = "Check that all references are up to date without modifying files. Exit with a non-zero exit code if a file is not up to date",
};
var excludeOption = new Option<string[]>("--exclude")
{
    Description = "Skip the files and folders matching the pattern (.gitignore syntax, relative to the current directory). Can be specified multiple times",
};
var gitTrackedOnlyOption = new Option<bool>("--git-tracked-only")
{
    Description = "Only process files tracked by Git. Untracked and ignored files are skipped",
};

var rootOption = new Option<string>("--root")
{
    Description = "The folder that contains the files the tool can read and write. By default, the Git repository that contains the file",
    HelpName = "folder",
};

RootCommand rootCommand = new("Update references");
rootCommand.Arguments.Add(pathsArgument);
rootCommand.Options.Add(recurseOption);
rootCommand.Options.Add(endOfLineOption);
rootCommand.Options.Add(checkOption);
rootCommand.Options.Add(excludeOption);
rootCommand.Options.Add(gitTrackedOnlyOption);
rootCommand.Options.Add(rootOption);
rootCommand.SetAction(async (result, cancellationToken) =>
{
    var recurse = result.CommandResult.GetRequiredValue(recurseOption);
    var paths = result.CommandResult.GetRequiredValue(pathsArgument);
    var eolOptionValue = result.CommandResult.GetRequiredValue(endOfLineOption);
    var check = result.CommandResult.GetValue(checkOption);
    var exclusions = new FileExclusions(result.CommandResult.GetValue(excludeOption) ?? []);
    var gitTrackedOnly = result.CommandResult.GetValue(gitTrackedOnlyOption);
    var hasErrors = false;

    FullPath? root = null;
    if (result.CommandResult.GetValue(rootOption) is { } rootValue)
    {
        if (!Directory.Exists(rootValue))
        {
            Console.Error.WriteLine($"Error: the folder '{rootValue}' of the option '--root' does not exist");
            return 1;
        }

        root = FullPath.FromPath(rootValue);
    }

    var files = new List<InputFile>();
    foreach (var path in paths)
    {
        var isDirectory = Directory.Exists(path);
        if (!isDirectory && !File.Exists(path))
        {
            Console.Error.WriteLine($"Error: the path '{path}' does not exist");
            hasErrors = true;
            continue;
        }

        IEnumerable<string> pathFiles;
        if (gitTrackedOnly)
        {
            try
            {
                pathFiles = (await GitTrackedFiles.GetFilesAsync(path, recurse, cancellationToken)).Where(file => !exclusions.IsExcluded(file, PathItemType.File));
            }
            catch (GitException ex)
            {
                Console.Error.WriteLine($"Error: cannot list the files tracked by Git in {path}: {ex.Message}");
                hasErrors = true;
                continue;
            }
        }
        else
        {
            pathFiles = exclusions.GetFiles(path, recurse, (folder, ex) =>
            {
                Console.Error.WriteLine($"Error in folder {folder}: cannot list the files: {ex.Message}");
                hasErrors = true;
            });
        }

        var inputFolder = isDirectory ? FullPath.FromPath(path) : FullPath.FromPath(path).Parent;
        files.AddRange(pathFiles.Select(file => new InputFile(file, inputFolder)));
    }

    var updater = new ReferenceUpdater(eolOptionValue, check, root);
    await updater.UpdateAsync(files, cancellationToken);
    return hasErrors || updater.HasErrors || updater.HasOutdatedFiles ? 1 : 0;
});

ParseResult parseResult = rootCommand.Parse(args);
return parseResult.Invoke();

public partial class Program;
