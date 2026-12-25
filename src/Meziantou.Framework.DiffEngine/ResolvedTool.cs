using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace Meziantou.Framework.DiffEngine;

/// <summary>A diff tool found on the machine.</summary>
public sealed class ResolvedTool
{
    private readonly LaunchArguments _launchArguments;

    internal ResolvedTool(DiffTool tool, string exePath, LaunchArguments launchArguments, bool supportsText, IEnumerable<string> binaryExtensions)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);
        ArgumentNullException.ThrowIfNull(binaryExtensions);

        Tool = tool;
        Name = tool.ToString();
        ExePath = exePath;
        _launchArguments = launchArguments;
        SupportsText = supportsText;
        BinaryExtensions = new ReadOnlyCollection<string>(binaryExtensions.Select(static extension => FileExtension.Normalize(extension)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public string Name { get; }
    public DiffTool Tool { get; }

    /// <summary>Gets the full path of the file to start. On Windows, it can be a batch file, such as <c>code.cmd</c>.</summary>
    public string ExePath { get; }

    public bool SupportsText { get; }
    public IReadOnlyCollection<string> BinaryExtensions { get; }

    /// <summary>Gets the arguments that compare two files, quoted for an executable.</summary>
    /// <param name="tempFile">The path of the file with the new content.</param>
    /// <param name="targetFile">The path of the file to compare it with, usually the one to update.</param>
    /// <returns>The command line, without the path of the tool.</returns>
    /// <remarks>
    /// Do not start a batch file (<c>.cmd</c>, <c>.bat</c>) with these arguments: <c>cmd.exe</c> interprets some characters of
    /// the paths, such as <c>&amp;</c> and <c>%</c>, and can run a part of a path as a command. <see cref="ExePath"/> is a
    /// batch file for some tools on Windows, such as Visual Studio Code. Use <see cref="CreateStartInfo(string, string)"/>
    /// to start the tool.
    /// </remarks>
    public string GetArguments(string tempFile, string targetFile)
    {
        return string.Join(' ', BuildLaunchArguments(tempFile, targetFile).Select(static argument => argument.ToCommandLine()));
    }

    /// <summary>Creates the start information of the process that compares two files.</summary>
    /// <param name="tempFile">The path of the file with the new content.</param>
    /// <param name="targetFile">The path of the file to compare it with, usually the one to update.</param>
    /// <returns>The start information to use with <see cref="Process.Start(ProcessStartInfo)"/>.</returns>
    /// <remarks>
    /// On Windows, a batch file is started with <c>cmd.exe</c>, and the paths are escaped for it. The console of
    /// <c>cmd.exe</c> has no window, except for the terminal tools (Vim and Neovim), which need it. Any other tool is
    /// started with <see cref="ProcessStartInfo.UseShellExecute"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">The tool is a batch file, and a path contains a character that <c>cmd.exe</c> cannot escape: a quote, a line feed, a carriage return or a null character.</exception>
    [UnsupportedOSPlatform("browser")]
    public ProcessStartInfo CreateStartInfo(string tempFile, string targetFile) => CreateStartInfo(tempFile, targetFile, additionalArguments: []);

    /// <summary>Creates the start information of the process that compares two files, with additional arguments.</summary>
    /// <param name="tempFile">The path of the file with the new content.</param>
    /// <param name="targetFile">The path of the file to compare it with, usually the one to update.</param>
    /// <param name="additionalArguments">The arguments to add before the ones that compare the files, such as <c>--wait</c> for Visual Studio Code. They are not quoted yet.</param>
    /// <returns>The start information to use with <see cref="Process.Start(ProcessStartInfo)"/>.</returns>
    /// <remarks><inheritdoc cref="CreateStartInfo(string, string)" path="/remarks/node()"/></remarks>
    /// <exception cref="ArgumentException">The tool is a batch file, and a path or an additional argument contains a character that <c>cmd.exe</c> cannot escape: a quote, a line feed, a carriage return or a null character.</exception>
    [UnsupportedOSPlatform("browser")]
    public ProcessStartInfo CreateStartInfo(string tempFile, string targetFile, IEnumerable<string> additionalArguments)
    {
        ArgumentNullException.ThrowIfNull(additionalArguments);

        LaunchArgument[] arguments = [.. additionalArguments.Select(LaunchArgument.FromValue), .. BuildLaunchArguments(tempFile, targetFile)];
        if (OperatingSystem.IsWindows() && IsBatchFile(ExePath))
        {
            var startInfo = CreateBatchFileStartInfo(ExePath, arguments);

            // The window of cmd.exe would stay behind the one of the tool, but a terminal tool draws in it
            startInfo.CreateNoWindow = Tool is not (DiffTool.Vim or DiffTool.Neovim);
            return startInfo;
        }

        return new ProcessStartInfo(ExePath, string.Join(' ', arguments.Select(static argument => argument.ToCommandLine())))
        {
            UseShellExecute = true,
        };
    }

    /// <summary>Creates the start information of a batch file.</summary>
    /// <remarks>
    /// <para>
    /// Windows runs a batch file with <c>cmd.exe</c>, which gives <c>&amp;</c>, <c>|</c>, <c>^</c>, <c>%</c> and a few other
    /// characters a meaning of their own: a path such as <c>C:\src\R&amp;D\file.txt</c> would be cut at <c>&amp;</c> and the
    /// rest run as another command. So <c>cmd.exe</c> is started explicitly, with each argument escaped for it.
    /// <c>/s</c> with the surrounding quotes makes <c>cmd.exe</c> remove exactly those quotes before it parses the command.
    /// </para>
    /// <para>
    /// The path of the batch file is between plain quotes: <c>cmd.exe</c> ends the name of the command at the first space
    /// that is not, so <c>^"</c> does not work for it. Only <c>%</c> has a meaning between plain quotes.
    /// </para>
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    internal static ProcessStartInfo CreateBatchFileStartInfo(string batchFilePath, IEnumerable<LaunchArgument> arguments)
    {
        // "%%" is not an escaped "%" on the command line: cmd.exe keeps the first "%", then replaces "%cd:~,%", an empty
        // substring of a variable that always exists, with nothing.
        var command = '"' + batchFilePath.Replace("%", "%%cd:~,%", StringComparison.Ordinal) + '"';
        var commandLine = string.Join(' ', [command, .. arguments.Select(static argument => argument.ToBatchFileCommandLine())]);
        return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /e:on /v:off /s /c \"" + commandLine + "\"")
        {
            UseShellExecute = false,
        };
    }

    private LaunchArgument[] BuildLaunchArguments(string tempFile, string targetFile)
    {
        ArgumentException.ThrowIfNullOrEmpty(tempFile);
        ArgumentException.ThrowIfNullOrEmpty(targetFile);

        return TargetPosition.TargetOnLeft
            ? _launchArguments.Left(tempFile, targetFile)
            : _launchArguments.Right(tempFile, targetFile);
    }

    private static bool IsBatchFile(string path)
    {
        var extension = Path.GetExtension(path);
        return string.Equals(extension, ".cmd", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".bat", StringComparison.OrdinalIgnoreCase);
    }
}
