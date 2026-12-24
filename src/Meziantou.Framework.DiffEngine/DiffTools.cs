namespace Meziantou.Framework.DiffEngine;

public static class DiffTools
{
    private static readonly LaunchArguments StandardArguments = new(StandardLeftArguments, StandardRightArguments);
    private static readonly LaunchArguments RiderArguments = new(RiderLeftArguments, RiderRightArguments);
    private static readonly LaunchArguments KDiff3Arguments = new(KDiff3LeftArguments, KDiff3RightArguments);
    private static readonly LaunchArguments SublimeMergeArguments = new(SublimeMergeLeftArguments, SublimeMergeRightArguments);
    private static readonly LaunchArguments TortoiseImageDiffArguments = new(TortoiseImageDiffLeftArguments, TortoiseImageDiffRightArguments);
    private static readonly LaunchArguments VimArguments = new(VimLeftArguments, VimRightArguments);
    private static readonly LaunchArguments VisualStudioCodeArguments = new(VisualStudioCodeLeftArguments, VisualStudioCodeRightArguments);
    private static readonly LaunchArguments VisualStudioArguments = new(VisualStudioLeftArguments, VisualStudioRightArguments);
    private static readonly LaunchArguments WinMergeArguments = new(WinMergeLeftArguments, WinMergeRightArguments);

    // Numeric ordering so "vim10" ranks above "vim9" and "Beyond Compare 10" above "Beyond Compare 5",
    // which plain ordinal comparison gets backwards. CompareOptions.NumericOrdering cannot be used here: it is
    // silently ignored in invariant globalization mode, which would put the older version first.
    private static readonly IComparer<string?> DirectoryNameComparer = new NumericNameComparer();

    private static readonly ToolDefinition[] Definitions =
    [
        new(
            DiffTool.MsWordDiff,
            SupportsText: false,
            BinaryExtensions: [".doc", ".docx"],
            LaunchArguments: StandardArguments,
            Windows: Windows(["diffword.exe"], @"%USERPROFILE%\.dotnet\tools\")),
        new(
            DiffTool.MsExcelDiff,
            SupportsText: false,
            BinaryExtensions: [".xls", ".xlsx"],
            LaunchArguments: StandardArguments,
            Windows: Windows(["diffexcel.exe"], @"%USERPROFILE%\.dotnet\tools\")),
        new(
            DiffTool.BeyondCompare,
            SupportsText: true,
            BinaryExtensions:
            [
                ".bin", ".svg", ".pdf", ".rtf", ".xlsx",
                ".bmp", ".gif", ".ico", ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".webp",
                ".7z", ".bz", ".bz2", ".tbz", ".tbz2", ".chm", ".deb", ".img", ".iso", ".gz", ".tgz", ".cab", ".rar", ".rpm", ".tar", ".wim", ".swm", ".xz", ".zip", ".zipx",
                ".jar", ".ear", ".war", ".bcpkg", ".nupkg", ".kmz",
            ],
            LaunchArguments: StandardArguments,
            Windows: Windows(["BComp.exe", "BCompare.exe"], @"%ProgramFiles%\Beyond Compare *\", @"%ProgramFiles(x86)%\Beyond Compare *\", @"%LocalAppData%\Programs\Beyond Compare *\"),
            Linux: Linux(["bcompare"]),
            Osx: Osx(["bcompare"], "/Applications/Beyond Compare.app/Contents/MacOS/")),
        new(
            DiffTool.P4Merge,
            SupportsText: true,
            BinaryExtensions:
            [
                ".svg", ".bmp", ".gif", ".jpg", ".jpeg", ".png", ".pbm", ".pgm", ".ppm", ".tif", ".tiff", ".xbm", ".xpm",
            ],
            LaunchArguments: StandardArguments,
            Windows: Windows(["p4merge.exe"], @"%ProgramFiles%\Perforce\", @"%ProgramFiles(x86)%\Perforce\"),
            Linux: Linux(["p4merge"]),
            Osx: Osx(["p4merge"], "/Applications/p4merge.app/Contents/MacOS/")),
        new(
            DiffTool.Kaleidoscope,
            SupportsText: true,
            BinaryExtensions:
            [
                ".bin", ".svg", ".bmp", ".gif", ".ico", ".jpg", ".jpeg", ".png", ".tif", ".tiff",
            ],
            LaunchArguments: StandardArguments,
            Osx: Osx(["ksdiff"], "/Applications/Kaleidoscope.app/Contents/MacOS/")),
        new(
            DiffTool.DeltaWalker,
            SupportsText: true,
            BinaryExtensions:
            [
                ".svg", ".bmp", ".gif", ".ico", ".j2k", ".jp2", ".jpg", ".pbm", ".pct", ".pgm", ".pic", ".pict", ".png", ".pnm", ".ppm", ".psd", ".tif",
                ".bz2", ".ear", ".gz", ".jar", ".tar", ".tbz2", ".tgz", ".zip",
                ".doc", ".docx", ".pdf", ".ppt", ".rtf", ".xls", ".xlsx",
            ],
            LaunchArguments: StandardArguments,
            Windows: Windows(["DeltaWalker.exe"], @"%ProgramFiles%\Deltopia\DeltaWalker\", @"%ProgramFiles%\DeltaWalker\"),
            Osx: Osx(["DeltaWalker"], "/Applications/DeltaWalker.app/Contents/MacOS/")),
        new(
            DiffTool.WinMerge,
            SupportsText: true,
            BinaryExtensions:
            [
                ".bin", ".svg",
                ".bmp", ".bw", ".cut", ".dds", ".exr", ".g3", ".gif", ".hdp", ".hdr", ".ico", ".iff", ".j2c", ".j2k", ".jif", ".jng", ".jp2", ".jpe", ".jpeg", ".jpg", ".jxr", ".koa", ".lbm", ".mng",
                ".pbm", ".pcd", ".pct", ".pcx", ".pfm", ".pgm", ".pic", ".pict", ".png", ".ppm", ".psd", ".ras", ".rgb", ".rgba", ".sgi", ".targa", ".tga", ".tif", ".tiff",
                ".wap", ".wbm", ".wbmp", ".wdp", ".webp", ".xbm", ".xpm",
            ],
            LaunchArguments: WinMergeArguments,
            Windows: Windows(["WinMergeU.exe"], @"%ProgramFiles%\WinMerge\", @"%LocalAppData%\Programs\WinMerge\")),
        new(
            DiffTool.TortoiseMerge,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: StandardArguments,
            Windows: Windows(["TortoiseMerge.exe"], @"%ProgramFiles%\TortoiseSVN\bin\", @"%ProgramFiles%\TortoiseGit\bin\")),
        new(
            DiffTool.TortoiseGitMerge,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: StandardArguments,
            Windows: Windows(["TortoiseGitMerge.exe"], @"%ProgramFiles%\TortoiseGit\bin\")),
        new(
            DiffTool.TortoiseGitIDiff,
            SupportsText: false,
            BinaryExtensions:
            [
                ".bmp", ".gif", ".ico", ".jpg", ".jpeg", ".png", ".tif", ".tiff",
            ],
            LaunchArguments: TortoiseImageDiffArguments,
            Windows: Windows(["TortoiseGitIDiff.exe"], @"%ProgramFiles%\TortoiseGit\bin\")),
        new(
            DiffTool.TortoiseIDiff,
            SupportsText: false,
            BinaryExtensions:
            [
                ".bmp", ".gif", ".ico", ".jpg", ".jpeg", ".png", ".tif", ".tiff",
            ],
            LaunchArguments: TortoiseImageDiffArguments,
            Windows: Windows(["TortoiseIDiff.exe"], @"%ProgramFiles%\TortoiseSVN\bin\")),
        new(
            DiffTool.KDiff3,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: KDiff3Arguments,
            Windows: Windows(["kdiff3.exe", "KDiff3.exe"], @"%ProgramFiles%\KDiff3\bin\", @"%ProgramFiles%\KDiff3\"),
            Linux: Linux(["kdiff3"]),
            Osx: Osx(["kdiff3"], "/Applications/kdiff3.app/Contents/MacOS/")),
        new(
            DiffTool.TkDiff,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: StandardArguments,
            Osx: Osx(["tkdiff"], "/Applications/TkDiff.app/Contents/MacOS/")),
        new(
            DiffTool.Guiffy,
            SupportsText: true,
            BinaryExtensions:
            [
                ".svg", ".bmp", ".gif", ".jpeg", ".jpg", ".png", ".wbmp",
            ],
            LaunchArguments: StandardArguments,
            Windows: Windows(["guiffy.exe"], @"%ProgramFiles%\Guiffy\"),
            Osx: Osx(["guiffy"])),
        new(
            DiffTool.ExamDiff,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: StandardArguments,
            Windows: Windows(["ExamDiff.exe"], @"%ProgramFiles%\ExamDiff Pro*\")),
        new(
            DiffTool.Diffinity,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: StandardArguments,
            Windows: Windows(["Diffinity.exe"], @"%ProgramFiles%\Diffinity\")),
        new(
            DiffTool.Rider,
            SupportsText: true,
            BinaryExtensions: [".svg"],
            LaunchArguments: RiderArguments,
            Windows: Windows(["rider64.exe", "rider.cmd"], @"%LOCALAPPDATA%\Programs\Rider*\bin\", @"%ProgramFiles%\JetBrains\JetBrains Rider *\bin\"),
            Linux: Linux(["rider.sh", "rider"], "%HOME%/.local/share/JetBrains/Toolbox/apps/rider/bin/"),
            Osx: Osx(["rider"], "/Applications/Rider.app/Contents/MacOS/", "/usr/local/bin/")),
        new(
            DiffTool.Vim,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: VimArguments,
            Windows: Windows(["vim.exe"], @"%ProgramFiles%\Vim\vim*\"),
            Linux: Linux(["vim"]),
            Osx: Osx(["vim"])),
        new(
            DiffTool.Neovim,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: VimArguments,
            Windows: Windows(["nvim.exe"], @"%ProgramFiles%\Neovim\bin\"),
            Linux: Linux(["nvim"]),
            Osx: Osx(["nvim"])),
        new(
            DiffTool.AraxisMerge,
            SupportsText: true,
            BinaryExtensions:
            [
                ".svg", ".bmp", ".cr2", ".dds", ".dng", ".gif", ".ico", ".jif", ".jpeg", ".jpg", ".png", ".tif", ".tiff", ".wdp",
            ],
            LaunchArguments: StandardArguments,

            // "compare" is also the name of a tool of ImageMagick, so it is not searched for in PATH
            Windows: Windows(["Compare.exe"], @"%ProgramFiles%\Araxis\Araxis Merge\") with { PathExecutableNames = [] },
            Osx: Osx(["compare", "arxdiff"], "/Applications/Araxis Merge.app/Contents/Utilities/") with { PathExecutableNames = ["arxdiff"] }),
        new(
            DiffTool.Meld,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: StandardArguments,
            Windows: Windows(["Meld.exe"], @"%LocalAppData%\Programs\Meld\", @"%ProgramFiles%\Meld\"),
            Linux: Linux(["meld"]),
            Osx: Osx(["meld"], "/Applications/meld.app/Contents/MacOS/")),
        new(
            DiffTool.SublimeMerge,
            SupportsText: true,
            BinaryExtensions: [],
            LaunchArguments: SublimeMergeArguments,
            Windows: Windows(["smerge.exe", "sublime_merge.exe"], @"%ProgramFiles%\Sublime Merge\"),
            Linux: Linux(["smerge"]),
            Osx: Osx(["smerge"], "/Applications/Sublime Merge.app/Contents/SharedSupport/bin/")),
        new(
            DiffTool.VisualStudioCode,
            SupportsText: true,
            BinaryExtensions: [".svg", ".bin"],
            LaunchArguments: VisualStudioCodeArguments,
            Windows: Windows(["code.cmd"], @"%LocalAppData%\Programs\Microsoft VS Code\bin\", @"%ProgramFiles%\Microsoft VS Code\bin\"),
            Linux: Linux(["code"]),
            Osx: Osx(["code"], "/Applications/Visual Studio Code.app/Contents/Resources/app/bin/")),
        new(
            DiffTool.VisualStudio,
            SupportsText: true,
            BinaryExtensions: [".svg"],
            LaunchArguments: VisualStudioArguments,
            Windows: Windows(
                ["devenv.exe"],
                @"%ProgramFiles%\Microsoft Visual Studio\*\Insiders\Common7\IDE\",
                @"%ProgramFiles%\Microsoft Visual Studio\*\Preview\Common7\IDE\",
                @"%ProgramFiles%\Microsoft Visual Studio\*\Community\Common7\IDE\",
                @"%ProgramFiles%\Microsoft Visual Studio\*\Professional\Common7\IDE\",
                @"%ProgramFiles%\Microsoft Visual Studio\*\Enterprise\Common7\IDE\")),
        new(
            DiffTool.Cursor,
            SupportsText: true,
            BinaryExtensions: [".svg", ".bin"],
            LaunchArguments: VisualStudioCodeArguments,
            Windows: Windows(["Cursor.exe"], @"%LocalAppData%\Programs\cursor\", @"%ProgramFiles%\Cursor\"),
            Linux: Linux(["cursor"]),
            Osx: Osx(["cursor"], "/Applications/Cursor.app/Contents/MacOS")),
    ];

    public static bool TryFindByName(DiffTool tool, [NotNullWhen(true)] out ResolvedTool? resolvedTool)
    {
        foreach (var definition in Definitions)
        {
            if (definition.Tool != tool)
                continue;

            return TryResolve(definition, throwIfEnvironmentVariableIsInvalid: true, out resolvedTool);
        }

        resolvedTool = null;
        return false;
    }

    public static bool TryFindByExtension(string extension, [NotNullWhen(true)] out ResolvedTool? resolvedTool)
    {
        ArgumentNullException.ThrowIfNull(extension);

        var tools = ResolveAvailableTools();

        // An empty extension is a legitimate input: Path.GetExtension returns it for a file that has none.
        // There is nothing to match against BinaryExtensions, so go straight to the text tool.
        if (!string.IsNullOrWhiteSpace(extension))
        {
            var normalizedExtension = FileExtension.Normalize(extension);
            foreach (var tool in tools)
            {
                if (tool.BinaryExtensions.Contains(normalizedExtension, StringComparer.OrdinalIgnoreCase))
                {
                    resolvedTool = tool;
                    return true;
                }
            }
        }

        resolvedTool = tools.FirstOrDefault(static t => t.SupportsText);
        return resolvedTool is not null;
    }

    internal static LaunchArguments GetLaunchArguments(DiffTool tool)
    {
        foreach (var definition in Definitions)
        {
            if (definition.Tool == tool)
                return definition.LaunchArguments;
        }

        throw new ArgumentOutOfRangeException(nameof(tool), tool, message: null);
    }

    private static List<ResolvedTool> ResolveAvailableTools()
    {
        var result = new List<ResolvedTool>();
        foreach (var definition in Definitions)
        {
            if (TryResolve(definition, throwIfEnvironmentVariableIsInvalid: false, out var resolvedTool))
            {
                result.Add(resolvedTool);
            }
        }

        return result;
    }

    private static bool TryResolve(ToolDefinition definition, bool throwIfEnvironmentVariableIsInvalid, [NotNullWhen(true)] out ResolvedTool? resolvedTool)
    {
        var platformSettings = GetPlatformSettings(definition);
        if (platformSettings is null)
        {
            resolvedTool = null;
            return false;
        }

        if (!TryResolveExecutable(definition.Tool, platformSettings, throwIfEnvironmentVariableIsInvalid, out var exePath))
        {
            resolvedTool = null;
            return false;
        }

        resolvedTool = new ResolvedTool(definition.Tool, exePath, definition.LaunchArguments, definition.SupportsText, definition.BinaryExtensions);
        return true;
    }

    private static PlatformSettings? GetPlatformSettings(ToolDefinition definition)
    {
        if (OperatingSystem.IsWindows())
            return definition.Windows;
        if (OperatingSystem.IsLinux())
            return definition.Linux;
        if (OperatingSystem.IsMacOS())
            return definition.Osx;

        return null;
    }

    private static bool TryResolveExecutable(DiffTool tool, PlatformSettings platformSettings, bool throwIfEnvironmentVariableIsInvalid, [NotNullWhen(true)] out string? exePath)
    {
        var environmentVariable = $"DiffEngine_{tool}";
        var basePath = Environment.GetEnvironmentVariable(environmentVariable);
        if (!string.IsNullOrWhiteSpace(basePath))
        {
            var trimmedPath = Environment.ExpandEnvironmentVariables(basePath.Trim().Trim('"'));
            if (TryResolveFile(trimmedPath, out exePath))
                return true;

            if (TryResolveFromDirectories([trimmedPath], platformSettings.ExecutableNames, out exePath))
                return true;

            if (throwIfEnvironmentVariableIsInvalid)
                throw new InvalidOperationException($"Could not find exe defined by {environmentVariable}. Path: {basePath}");

            // The variable points at an executable that is no longer there. Skip the tool rather than silently
            // falling back to another installation of it, and let the caller keep looking at the other tools.
            return false;
        }

        return TryResolveFromDirectories(platformSettings.SearchDirectories, platformSettings.ExecutableNames, out exePath) ||
               TryResolveFromPath(platformSettings.PathExecutableNames, out exePath);
    }

    private static bool TryResolveFromPath(IReadOnlyList<string> executableNames, [NotNullWhen(true)] out string? exePath)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            exePath = null;
            return false;
        }

        var pathDirectories = path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return TryResolveFromDirectories(pathDirectories, executableNames, out exePath);
    }

    private static bool TryResolveFromDirectories(IEnumerable<string> directories, IReadOnlyList<string> executableNames, [NotNullWhen(true)] out string? exePath)
    {
        foreach (var directoryPattern in directories)
        {
            foreach (var directory in EnumerateDirectories(directoryPattern))
            {
                foreach (var executableName in GetExecutableCandidates(executableNames))
                {
                    var candidate = Path.Combine(directory, executableName);
                    if (TryResolveFile(candidate, out exePath))
                    {
                        return true;
                    }
                }
            }
        }

        exePath = null;
        return false;
    }

    private static bool TryResolveFile(string path, [NotNullWhen(true)] out string? exePath)
    {
        var expandedPath = Environment.ExpandEnvironmentVariables(path);
        if (expandedPath.Contains('*', StringComparison.Ordinal))
        {
            if (TryResolveWildcard(expandedPath, out exePath))
                return true;
        }
        else if (IsExecutableFile(expandedPath))
        {
            exePath = FullPath.FromPath(expandedPath);
            return true;
        }

        exePath = null;
        return false;
    }

    private static bool IsExecutableFile(string path)
    {
        if (!File.Exists(path))
            return false;

        if (OperatingSystem.IsWindows())
            return true;

        // As a shell does, skip a file that cannot run, so that the tool is found in the next folder. The mode of a link
        // is the one of its target.
        try
        {
            return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) is not UnixFileMode.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryResolveWildcard(string path, [NotNullWhen(true)] out string? exePath)
    {
        var filePart = Path.GetFileName(path);
        var directoryPart = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(filePart) || string.IsNullOrEmpty(directoryPart))
        {
            exePath = null;
            return false;
        }

        foreach (var directory in EnumerateDirectories(directoryPart))
        {
            var candidate = Path.Combine(directory, filePart);
            if (!candidate.Contains('*', StringComparison.Ordinal) && IsExecutableFile(candidate))
            {
                exePath = FullPath.FromPath(candidate);
                return true;
            }
        }

        exePath = null;
        return false;
    }

    private static IEnumerable<string> EnumerateDirectories(string directoryPattern)
    {
        if (string.IsNullOrWhiteSpace(directoryPattern))
            yield break;

        var expandedPattern = Environment.ExpandEnvironmentVariables(directoryPattern.Trim().Trim('"'));
        if (!expandedPattern.Contains('*', StringComparison.Ordinal))
        {
            if (Directory.Exists(expandedPattern))
            {
                yield return expandedPattern;
            }

            yield break;
        }

        // The root can have several segments, such as "\\server\share" and "\\?\D:\"
        var patternRoot = Path.GetPathRoot(expandedPattern) ?? "";
        var currentRoots = new List<string>
        {
            patternRoot.Length is 0 ? "." : patternRoot,
        };

        foreach (var segment in expandedPattern[patternRoot.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]))
        {
            if (segment.Length == 0)
                continue;

            var nextRoots = new List<string>();
            foreach (var root in currentRoots)
            {
                if (segment.Contains('*', StringComparison.Ordinal))
                {
                    try
                    {
                        // Order by name so the newest version wins deterministically. Last-write time looks like a
                        // proxy for "newest" but a directory's timestamp changes whenever its direct children do,
                        // so an update to an older version would promote it above a newer one.
                        nextRoots.AddRange(
                            Directory
                                .EnumerateDirectories(root, segment)
                                .OrderByDescending(Path.GetFileName, DirectoryNameComparer));
                    }
                    catch (DirectoryNotFoundException)
                    {
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
                else
                {
                    var candidate = Path.Combine(root, segment);
                    if (Directory.Exists(candidate))
                    {
                        nextRoots.Add(candidate);
                    }
                }
            }

            if (nextRoots.Count == 0)
                yield break;

            currentRoots = nextRoots;
        }

        foreach (var root in currentRoots)
        {
            yield return root;
        }
    }

    private static HashSet<string> GetExecutableCandidates(IReadOnlyList<string> executableNames)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var executableName in executableNames)
        {
            result.Add(executableName);
            if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Path.GetExtension(executableName)))
            {
                foreach (var extension in GetWindowsExecutableExtensions())
                {
                    result.Add(executableName + extension);
                }
            }
        }

        return result;
    }

    private static string[] GetWindowsExecutableExtensions()
    {
        var pathExtensions = Environment.GetEnvironmentVariable("PATHEXT");
        if (string.IsNullOrWhiteSpace(pathExtensions))
        {
            return [".exe", ".cmd", ".bat", ".com"];
        }

        return pathExtensions.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static LaunchArgument[] StandardLeftArguments(string temp, string target) => [Value(target), Value(temp)];
    private static LaunchArgument[] StandardRightArguments(string temp, string target) => [Value(temp), Value(target)];

    private static LaunchArgument[] RiderLeftArguments(string temp, string target) => [Option("diff"), Value(target), Value(temp)];
    private static LaunchArgument[] RiderRightArguments(string temp, string target) => [Option("diff"), Value(temp), Value(target)];

    // Without this option, KDiff3 writes a .orig file next to the file it saves
    private static LaunchArgument[] KDiff3LeftArguments(string temp, string target) => [Value(target), Value(temp), Option("--cs"), Option("CreateBakFiles=0")];
    private static LaunchArgument[] KDiff3RightArguments(string temp, string target) => [Value(temp), Value(target), Option("--cs"), Option("CreateBakFiles=0")];

    private static LaunchArgument[] SublimeMergeLeftArguments(string temp, string target) => [Option("mergetool"), Value(target), Value(temp)];
    private static LaunchArgument[] SublimeMergeRightArguments(string temp, string target) => [Option("mergetool"), Value(temp), Value(target)];

    private static LaunchArgument[] TortoiseImageDiffLeftArguments(string temp, string target) => [new("/left:", target), new("/right:", temp)];
    private static LaunchArgument[] TortoiseImageDiffRightArguments(string temp, string target) => [new("/left:", temp), new("/right:", target)];

    private static LaunchArgument[] VimLeftArguments(string temp, string target) => [Option("-d"), Value(target), Value(temp)];
    private static LaunchArgument[] VimRightArguments(string temp, string target) => [Option("-d"), Value(temp), Value(target)];

    private static LaunchArgument[] VisualStudioCodeLeftArguments(string temp, string target) => [Option("--diff"), Value(target), Value(temp)];
    private static LaunchArgument[] VisualStudioCodeRightArguments(string temp, string target) => [Option("--diff"), Value(temp), Value(target)];

    private static LaunchArgument[] VisualStudioLeftArguments(string temp, string target) => [Option("/diff"), Value(target), Value(temp), Title(target), Title(temp)];
    private static LaunchArgument[] VisualStudioRightArguments(string temp, string target) => [Option("/diff"), Value(temp), Value(target), Title(temp), Title(target)];

    private static LaunchArgument[] WinMergeLeftArguments(string temp, string target)
    {
        return [Option("/u"), Option("/wr"), Option("/e"), Value(target), Value(temp), Option("/dl"), Title(target), Option("/dr"), Title(temp), Option("/cfg"), Option("Backup/EnableFile=0")];
    }

    private static LaunchArgument[] WinMergeRightArguments(string temp, string target)
    {
        return [Option("/u"), Option("/wl"), Option("/e"), Value(temp), Value(target), Option("/dl"), Title(temp), Option("/dr"), Title(target), Option("/cfg"), Option("Backup/EnableFile=0")];
    }

    private static LaunchArgument Option(string option) => LaunchArgument.FromOption(option);
    private static LaunchArgument Value(string value) => LaunchArgument.FromValue(value);
    private static LaunchArgument Title(string path) => LaunchArgument.FromValue(Path.GetFileName(path));

    private static PlatformSettings Windows(string[] executableNames, params string[] searchDirectories) => new(executableNames, searchDirectories);
    private static PlatformSettings Linux(string[] executableNames, params string[] searchDirectories) => new(executableNames, searchDirectories);
    private static PlatformSettings Osx(string[] executableNames, params string[] searchDirectories) => new(executableNames, searchDirectories);

    private sealed record ToolDefinition(
        DiffTool Tool,
        bool SupportsText,
        string[] BinaryExtensions,
        LaunchArguments LaunchArguments,
        PlatformSettings? Windows = null,
        PlatformSettings? Linux = null,
        PlatformSettings? Osx = null);

    /// <summary>Orders names so that an embedded number compares by value, independently of the globalization mode.</summary>
    private sealed class NumericNameComparer : IComparer<string?>
    {
        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
                return 0;

            if (x is null)
                return -1;

            if (y is null)
                return 1;

            var xIndex = 0;
            var yIndex = 0;

            while (xIndex < x.Length && yIndex < y.Length)
            {
                if (char.IsAsciiDigit(x[xIndex]) && char.IsAsciiDigit(y[yIndex]))
                {
                    var comparison = CompareNumbers(x, ref xIndex, y, ref yIndex);
                    if (comparison != 0)
                        return comparison;
                }
                else
                {
                    var comparison = char.ToUpperInvariant(x[xIndex]).CompareTo(char.ToUpperInvariant(y[yIndex]));
                    if (comparison != 0)
                        return comparison;

                    xIndex++;
                    yIndex++;
                }
            }

            return (x.Length - xIndex).CompareTo(y.Length - yIndex);
        }

        private static int CompareNumbers(string x, ref int xIndex, string y, ref int yIndex)
        {
            // Leading zeros do not change the value, so they are skipped before the digits are counted.
            while (xIndex < x.Length && x[xIndex] == '0')
                xIndex++;

            while (yIndex < y.Length && y[yIndex] == '0')
                yIndex++;

            var xStart = xIndex;
            var yStart = yIndex;

            while (xIndex < x.Length && char.IsAsciiDigit(x[xIndex]))
                xIndex++;

            while (yIndex < y.Length && char.IsAsciiDigit(y[yIndex]))
                yIndex++;

            var xDigits = x.AsSpan(xStart, xIndex - xStart);
            var yDigits = y.AsSpan(yStart, yIndex - yStart);

            // The longer run of digits is the larger number once leading zeros are gone.
            return xDigits.Length != yDigits.Length
                ? xDigits.Length.CompareTo(yDigits.Length)
                : xDigits.SequenceCompareTo(yDigits);
        }
    }

    private sealed record PlatformSettings(string[] ExecutableNames, string[] SearchDirectories)
    {
        /// <summary>The names searched for in <c>PATH</c>, where another program can have the name of the tool.</summary>
        public string[] PathExecutableNames { get; init; } = ExecutableNames;
    }
}
