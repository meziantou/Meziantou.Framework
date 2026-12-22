using System.IO.Enumeration;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>Writes the generated files, or compares them with the existing ones. It is shared by the library, the MSBuild task and the command-line tool.</summary>
internal static class PublicApiFileSystem
{
    public static void WriteToDirectory(IReadOnlyList<PublicApiFile> files, string outputDirectory, bool deleteUnexpectedFiles)
    {
        ArgumentException.ThrowIfNullOrEmpty(outputDirectory);

        Directory.CreateDirectory(outputDirectory);

        // Delete before writing: on a case-insensitive file system, a file whose name only changes by case is then written with its new name
        if (deleteUnexpectedFiles)
        {
            DeleteUnexpectedFiles(files, outputDirectory);
        }

        foreach (var file in files)
        {
            WriteFile(file, Path.Combine(outputDirectory, file.RelativePath));
        }
    }

    /// <summary>Writes a file, except when it already has the same content: its modification time does not change, so the projects that compile it are not built again.</summary>
    public static void WriteFile(PublicApiFile file, string path)
    {
        var content = Encoding.UTF8.GetBytes(file.Content);
        if (HasContent(path, content))
            return;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(path, content);
    }

    /// <summary>Compares a generated file with an existing file, without its line endings, and returns the differences.</summary>
    public static IReadOnlyList<string> ValidateFile(PublicApiFile expectedFile, string path)
    {
        if (!File.Exists(path))
            return [$"Expected file '{path}' does not exist."];

        if (!string.Equals(expectedFile.Content.ReplaceLineEndings("\n"), File.ReadAllText(path).ReplaceLineEndings("\n"), StringComparison.Ordinal))
            return [$"File '{path}' is out of date."];

        return [];
    }

    /// <summary>Compares the generated files with the files of a directory, and returns the differences.</summary>
    public static IReadOnlyList<string> ValidateDirectory(IReadOnlyList<PublicApiFile> expectedFiles, string outputDirectory)
    {
        var fullOutputDirectory = Path.GetFullPath(outputDirectory);
        var errors = new List<string>();
        var expectedPaths = new HashSet<string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var expectedFile in expectedFiles)
        {
            var path = Path.GetFullPath(Path.Combine(fullOutputDirectory, expectedFile.RelativePath));
            expectedPaths.Add(path);
            errors.AddRange(ValidateFile(expectedFile, path));
        }

        if (Directory.Exists(fullOutputDirectory))
        {
            errors.AddRange(EnumerateFiles(fullOutputDirectory)
                .Where(path => !expectedPaths.Contains(path))
                .Select(static path => $"Unexpected file '{path}' exists in the output directory."));
        }

        return errors;
    }

    private static void DeleteUnexpectedFiles(IReadOnlyList<PublicApiFile> files, string outputDirectory)
    {
        var fullOutputDirectory = Path.GetFullPath(outputDirectory);
        var expectedPaths = new HashSet<string>(files.Select(file => Path.GetFullPath(Path.Combine(fullOutputDirectory, file.RelativePath))), StringComparer.Ordinal);
        foreach (var path in EnumerateFiles(fullOutputDirectory).ToArray())
        {
            if (!expectedPaths.Contains(path))
            {
                File.Delete(path);
            }
        }

        // Deepest directories first, so that a directory that only contains empty directories is deleted too
        foreach (var directory in EnumerateDirectories(fullOutputDirectory).OrderByDescending(static path => path.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
    }

    private static bool HasContent(string path, byte[] content)
    {
        var file = new FileInfo(path);

        // The length of a link is not the length of its target
        if (!file.Exists || (file.LinkTarget is null && file.Length != content.Length))
            return false;

        return File.ReadAllBytes(path).AsSpan().SequenceEqual(content);
    }

    private static FileSystemEnumerable<string> EnumerateFiles(string directory)
    {
        return Enumerate(directory, static (ref entry) => !entry.IsDirectory);
    }

    private static FileSystemEnumerable<string> EnumerateDirectories(string directory)
    {
        return Enumerate(directory, static (ref entry) => entry.IsDirectory && !IsLink(ref entry));
    }

    // The links to directories are ignored: what they contain is not in the output directory, and a link to a parent directory is a loop.
    // The hidden files are enumerated.
    private static FileSystemEnumerable<string> Enumerate(string directory, FileSystemEnumerable<string>.FindPredicate predicate)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false };
        return new FileSystemEnumerable<string>(directory, static (ref entry) => entry.ToFullPath(), options)
        {
            ShouldIncludePredicate = predicate,
            ShouldRecursePredicate = static (ref entry) => !IsLink(ref entry),
        };
    }

    // Some reparse points are not links, such as the directories synchronized with a cloud storage
    private static bool IsLink(ref FileSystemEntry entry)
    {
        return entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.ToFileSystemInfo().LinkTarget is not null;
    }
}
