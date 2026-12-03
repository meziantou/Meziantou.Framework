using System.Runtime.InteropServices;

namespace Meziantou.Framework.DependencyScanning;

/// <summary>Provides context information about a candidate file during the scanning process.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly ref struct CandidateFileContext
{
    private static readonly char[] DirectorySeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    public CandidateFileContext(ReadOnlySpan<char> rootDirectory, ReadOnlySpan<char> directory, ReadOnlySpan<char> fileName)
    {
        RootDirectory = rootDirectory;
        Directory = directory;
        FileName = fileName;
    }

    /// <summary>Gets the root directory path of the scan operation.</summary>
    public ReadOnlySpan<char> RootDirectory { get; }

    /// <summary>Gets the directory path containing the file.</summary>
    public ReadOnlySpan<char> Directory { get; }

    /// <summary>Gets the file name without the directory path.</summary>
    public ReadOnlySpan<char> FileName { get; }

    /// <summary>Determines whether the file name matches the specified value.</summary>
    /// <param name="fileName">The file name to compare.</param>
    /// <param name="ignoreCase">Whether to perform a case-insensitive comparison.</param>
    /// <returns><see langword="true"/> if the file names match; otherwise, <see langword="false"/>.</returns>
    public bool HasFileName(string fileName, bool ignoreCase)
    {
        return FileName.Equals(fileName, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>Determines whether the file has the specified extension.</summary>
    /// <param name="extension">The extension to check (including the leading dot).</param>
    /// <param name="ignoreCase">Whether to perform a case-insensitive comparison.</param>
    /// <returns><see langword="true"/> if the file has the specified extension; otherwise, <see langword="false"/>.</returns>
    public bool HasExtension(string extension, bool ignoreCase)
    {
        return Path.GetExtension(FileName).Equals(extension, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>Determines whether the file has any of the specified extensions.</summary>
    /// <param name="extensions">The collection of extensions to check (each including the leading dot).</param>
    /// <param name="ignoreCase">Whether to perform a case-insensitive comparison.</param>
    /// <returns><see langword="true"/> if the file has any of the specified extensions; otherwise, <see langword="false"/>.</returns>
    public bool HasExtension(ReadOnlySpan<string> extensions, bool ignoreCase)
    {
        var fileExtension = Path.GetExtension(FileName);
        var comparisonType = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var extension in extensions)
        {
            if (fileExtension.Equals(extension, comparisonType))
                return true;
        }

        return false;
    }

    /// <summary>Gets the directory path relative to the root directory, or an empty span when the directory is not under the root directory.</summary>
    public ReadOnlySpan<char> RelativeDirectory
    {
        get
        {
            var root = RootDirectory.TrimEnd(DirectorySeparators);
            var directory = Directory.TrimEnd(DirectorySeparators);
            if (directory.Length <= root.Length || !directory.StartsWith(root, StringComparison.Ordinal))
                return "";

            if (Array.IndexOf(DirectorySeparators, directory[root.Length]) < 0)
                return "";

            return directory[(root.Length + 1)..];
        }
    }

    /// <summary>Determines whether the file is in the directory at <paramref name="relativeDirectory"/> from the root of the scan or from the root of a git working tree.</summary>
    /// <param name="relativeDirectory">The directory, relative to the root, such as <c>.github/workflows</c>, or an empty string for the root itself. Both directory separators are accepted.</param>
    /// <returns><see langword="true"/> if the file is in this directory; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// A scan can start above several repositories, such as a folder that contains all of them, or inside one. The
    /// directory that ends with <paramref name="relativeDirectory"/> is then at the root of a working tree when the
    /// directory above it contains a <c>.git</c> directory, or the <c>.git</c> file of a worktree or a submodule. The
    /// physical disk is only checked when the path ends with <paramref name="relativeDirectory"/>, and the check ignores
    /// <see cref="ScannerOptions.FileSystem"/>. The names are compared case-sensitively.
    /// </remarks>
    public bool IsInRepositoryDirectory(string relativeDirectory)
    {
        ArgumentNullException.ThrowIfNull(relativeDirectory);

        var expected = relativeDirectory.AsSpan().Trim(['/', '\\']);
        if (PathEquals(RelativeDirectory, expected))
            return true;

        var directory = Directory.TrimEnd(DirectorySeparators);
        if (!TryGetBaseDirectory(directory, expected, out var baseDirectory))
            return false;

        return Path.Exists(Path.Join(baseDirectory, ".git"));
    }

    private static bool PathEquals(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length != right.Length)
            return false;

        for (var i = 0; i < left.Length; i++)
        {
            if (!CharEquals(left[i], right[i]))
                return false;
        }

        return true;
    }

    private static bool CharEquals(char left, char right)
    {
        return left == right || (IsDirectorySeparator(left) && IsDirectorySeparator(right));
    }

    // The scanners have always accepted both separators on every platform
    private static bool IsDirectorySeparator(char c) => c is '/' or '\\';

    // Gets the directory that contains the relative directory when the directory ends with it
    private static bool TryGetBaseDirectory(ReadOnlySpan<char> directory, ReadOnlySpan<char> relativeDirectory, out ReadOnlySpan<char> baseDirectory)
    {
        baseDirectory = default;
        if (directory.IsEmpty)
            return false;

        if (relativeDirectory.IsEmpty)
        {
            baseDirectory = directory;
            return true;
        }

        var separatorIndex = directory.Length - relativeDirectory.Length - 1;
        if (separatorIndex < 0 || !IsDirectorySeparator(directory[separatorIndex]) || !PathEquals(directory[(separatorIndex + 1)..], relativeDirectory))
            return false;

        // The parent of "/.github" is the root of the file system, which keeps its separator
        baseDirectory = separatorIndex is 0 ? directory[..1] : directory[..separatorIndex];
        return true;
    }
}
