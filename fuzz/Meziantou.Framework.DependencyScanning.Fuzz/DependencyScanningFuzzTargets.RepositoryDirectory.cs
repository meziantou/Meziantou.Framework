using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.DependencyScanning.Fuzz;

/// <summary>
/// <see cref="CandidateFileContext.IsInRepositoryDirectory(string)"/> accepts a directory at the relative directory from
/// the root of the scan, accepts only directories whose path ends with the relative directory, and does not depend on
/// the separators used in the relative directory.
/// </summary>
public static partial class DependencyScanningFuzzTargets
{
    // Does not exist, so no .git directory can make a directory under it match
    private const string RepositoryDirectoryRoot = "/meziantou-fuzz-missing-root";

    private static string[] RepositoryDirectoryTokens => ["\n", "/", "\\", ".git", ".github", ".gitlab", "workflows", ".", "..", RepositoryDirectoryRoot];

    /// <summary>The first line is the relative directory, the rest is the directory of the file.</summary>
    [FuzzTarget("repository-directory")]
    [FuzzSeedSource(nameof(GetRepositoryDirectorySeeds))]
    [FuzzDictionary(nameof(RepositoryDirectoryTokens))]
    internal static void IsInRepositoryDirectory(ReadOnlySpan<byte> data)
    {
        var relativeDirectory = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var directory = FuzzText.Decode(data);

        var result = new CandidateFileContext(RepositoryDirectoryRoot, directory, "file.yml").IsInRepositoryDirectory(relativeDirectory);
        var normalizedRelativeDirectory = Normalize(relativeDirectory).Trim('/');
        if (result)
        {
            FuzzAssert.True(normalizedRelativeDirectory.Length is 0 || Normalize(directory).TrimEnd('/').EndsWith(normalizedRelativeDirectory, StringComparison.Ordinal), $"'{directory}' does not end with '{relativeDirectory}'");
        }

        var otherSeparators = new CandidateFileContext(RepositoryDirectoryRoot, directory, "file.yml").IsInRepositoryDirectory(relativeDirectory.Replace('/', '\\'));
        FuzzAssert.Equal(result, otherSeparators, $"The separators of '{relativeDirectory}' change the result for '{directory}'");

        var directoryUnderRoot = RepositoryDirectoryRoot + "/" + normalizedRelativeDirectory;
        FuzzAssert.True(new CandidateFileContext(RepositoryDirectoryRoot, directoryUnderRoot, "file.yml").IsInRepositoryDirectory(relativeDirectory), $"'{directoryUnderRoot}' is not at '{relativeDirectory}' from the root");

        static string Normalize(string path) => path.Replace('\\', '/');
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRepositoryDirectorySeeds()
    {
        (string RelativeDirectory, string Directory)[] inputs =
        [
            (".github/workflows", RepositoryDirectoryRoot + "/.github/workflows"),
            (".github\\workflows", RepositoryDirectoryRoot + "/.github/workflows"),
            ("/.github/workflows/", RepositoryDirectoryRoot + "/.github/workflows/"),
            ("", RepositoryDirectoryRoot),
            ("", RepositoryDirectoryRoot + "/.github"),
            (".github/workflows", RepositoryDirectoryRoot + "/sub/.github/workflows"),
            (".github/workflows", RepositoryDirectoryRoot + "/repo/x.github/workflows"),
            (".github/workflows", "/.github/workflows"),
            (".github", "/repo/.github"),
        ];

        for (var i = 0; i < inputs.Length; i++)
        {
            yield return ("repository-directory-" + i, Encoding.UTF8.GetBytes(inputs[i].RelativeDirectory + "\n" + inputs[i].Directory));
        }
    }
}
