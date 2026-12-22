namespace Meziantou.Framework.Globbing;

/// <summary>Options for <see cref="GitIgnoreMatcher"/>.</summary>
public sealed class GitIgnoreMatcherOptions
{
    /// <summary>
    ///     Gets or sets a value indicating whether the <c>info/exclude</c> file of the git directory of the repository is
    ///     read. The default value is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    ///     The git directory is the <c>.git</c> directory of the root directory. When <c>.git</c> is a file, as in a
    ///     worktree or a submodule, the file is read from the common git directory it points to.
    /// </remarks>
    public bool UseRepositoryExcludeFile { get; set; } = true;

    /// <summary>
    ///     Gets or sets a value indicating whether the case of the paths is ignored. The default value is
    ///     <see langword="null"/>: the <c>core.ignorecase</c> setting of the repository decides, as for git.
    /// </summary>
    /// <remarks>
    ///     <c>git init</c> sets <c>core.ignorecase</c> when the file system ignores the case, which is the default on Windows
    ///     and macOS. Only the <c>config</c> file of the repository is read, without the files it includes. The case matters
    ///     when the repository does not set <c>core.ignorecase</c>, or when the root directory is not a repository. git only
    ///     ignores the case of the ASCII letters, whereas <see cref="GlobOptions.IgnoreCase"/> ignores the case of every
    ///     letter.
    /// </remarks>
    public bool? IgnoreCase { get; set; }

    /// <summary>
    ///     Gets or sets the path of the global excludes file, which git reads from the <c>core.excludesFile</c>
    ///     setting. The default value is <see langword="null"/>: no global excludes file is read.
    /// </summary>
    /// <remarks>
    ///     <see cref="GitIgnoreMatcher"/> does not read this setting from the git configuration. When <c>core.excludesFile</c> is not set,
    ///     git reads <c>$XDG_CONFIG_HOME/git/ignore</c>, or <c>~/.config/git/ignore</c> when <c>XDG_CONFIG_HOME</c> is not
    ///     set. A file that does not exist is skipped.
    /// </remarks>
    public string? GlobalExcludesFile { get; set; }
}
