namespace Meziantou.Framework.Globbing;

/// <summary>The ignore rules that apply to the entries of one directory of a git working tree.</summary>
/// <remarks>
///     <para>
///         Use it instead of <see cref="GitIgnoreMatcher.IsIgnored(ReadOnlySpan{char}, PathItemType)"/> to walk a working
///         tree: the rules of a directory are computed from the ones of its parent, so the parent directories are not
///         evaluated again for each entry.
///     </para>
///     <para>
///         The directory itself is considered as not ignored. Do not walk the directories that <see cref="IsIgnored"/>
///         reports as ignored: git ignores everything below them.
///     </para>
///     <para>The instances are immutable and can be used from several threads.</para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globbing.Tests/GitIgnoreMatcherTests.cs" ref:region="GitIgnoreDirectory_Usage" ref:dedent="true">
/// using var rootDirectory = TemporaryDirectory.Create();
/// rootDirectory.CreateTextFile(".gitignore", "*.log\nbin/\n");
/// rootDirectory.CreateTextFile("src/.gitignore", "!important.log\n");
///
/// var root = new GitIgnoreMatcher(rootDirectory.FullPath).GetDirectory("");
/// Assert.True(root.IsIgnored("bin", PathItemType.Directory));
/// Assert.False(root.IsIgnored("src", PathItemType.Directory));
/// Assert.True(root.IsIgnored("important.log", PathItemType.File));
///
/// // The rules of a subdirectory are the ones of its parent, and the ones of its .gitignore file
/// var src = root.GetSubdirectory("src");
/// Assert.True(src.IsIgnored("trace.log", PathItemType.File));
/// Assert.False(src.IsIgnored("important.log", PathItemType.File));
/// </code>
/// </example>
public sealed class GitIgnoreDirectory
{
    private readonly GitIgnoreMatcher _matcher;

    // The path relative to the root directory of the matcher
    private readonly string _path;

    private readonly GlobCollection[] _patterns;

    internal GitIgnoreDirectory(GitIgnoreMatcher matcher, string path, GlobCollection[] patterns)
    {
        _matcher = matcher;
        _path = path;
        _patterns = patterns;
    }

    /// <summary>Determines whether an entry of the directory is ignored.</summary>
    /// <param name="name">The name of the entry, without its directory.</param>
    /// <param name="itemType">The type of the entry. A symbolic link is a file, even when its target is a directory.</param>
    /// <returns><see langword="true"/> if a rule ignores the entry; otherwise, <see langword="false"/>.</returns>
    public bool IsIgnored(ReadOnlySpan<char> name, PathItemType itemType) => GitIgnoreMatcher.IsExcluded(_patterns, _path, name, itemType);

    /// <summary>Gets the rules that apply to the entries of a subdirectory, reading its <c>.gitignore</c> file.</summary>
    /// <param name="name">The name of the subdirectory.</param>
    public GitIgnoreDirectory GetSubdirectory(ReadOnlySpan<char> name)
    {
        var path = _path.Length is 0 ? name.ToString() : string.Concat(_path, "/", name);
        return new GitIgnoreDirectory(_matcher, path, _matcher.AddGitIgnoreFile(_patterns, path));
    }
}
