using Meziantou.Framework.Globbing;

namespace Meziantou.Framework.DependencyScanning.Internals;

/// <summary>Finds the ignore rules of the directories of a scan, which can contain several git working trees.</summary>
internal static class GitIgnoreRules
{
    /// <summary>Gets the rules of the directory a scan starts from, which can be in a working tree, or contain some.</summary>
    /// <returns>The rules, or <see langword="null"/> when the directory is not in a working tree.</returns>
    public static GitIgnoreDirectory? GetRootDirectory(string rootDirectory)
    {
        for (var directory = rootDirectory; !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
        {
            if (IsWorkingTreeRoot(directory))
                return new GitIgnoreMatcher(directory).GetDirectory(rootDirectory.AsSpan(directory.Length).TrimStart([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]));
        }

        return null;
    }

    /// <summary>Gets the rules of a directory from the ones of its parent. The root of a nested working tree, such as a submodule, starts new rules.</summary>
    public static GitIgnoreDirectory? GetSubdirectory(string directory, GitIgnoreDirectory? parent)
    {
        if (IsWorkingTreeRoot(directory))
            return new GitIgnoreMatcher(directory).GetDirectory([]);

        return parent?.GetSubdirectory(Path.GetFileName(directory.AsSpan()));
    }

    // .git is a file in a worktree or in a submodule
    private static bool IsWorkingTreeRoot(string directory) => Path.Exists(Path.Join(directory, ".git"));
}
