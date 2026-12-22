namespace Meziantou.Framework.Globbing;

/// <summary>Options for enumerating the files that match a glob pattern. They can be given to every method that takes <see cref="EnumerationOptions"/>.</summary>
/// <remarks>
///     As for any <see cref="EnumerationOptions"/>, the subdirectories are only enumerated when
///     <see cref="EnumerationOptions.RecurseSubdirectories"/> is set, and the hidden files are skipped unless
///     <see cref="EnumerationOptions.AttributesToSkip"/> is changed.
/// </remarks>
public sealed class GlobEnumerationOptions : EnumerationOptions
{
    /// <summary>
    ///     Gets or sets a value indicating whether the enumeration goes into the directories that are symbolic links or
    ///     junctions. The default value is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    ///     A link can lead outside the enumerated directory. When it leads to one of its parent directories, the same
    ///     files are returned many times, until the path is too long for the file system. Set
    ///     <see cref="EnumerationOptions.MaxRecursionDepth"/> to limit the depth.
    /// </remarks>
    public bool FollowDirectoryLinks { get; set; }

    /// <summary>
    ///     Gets or sets a value indicating whether a pattern can only return the files of the enumerated directory. The
    ///     default value is <see langword="false"/>: an absolute pattern, or an <see cref="GlobDialect.MSBuild"/> pattern
    ///     that starts with <c>..</c>, returns files outside the directory.
    /// </summary>
    /// <remarks>
    ///     Set it when the pattern comes from an untrusted source. The <see cref="GlobDialect.Git"/>,
    ///     <see cref="GlobDialect.GitHubCodeOwners"/> and <see cref="GlobDialect.GitLabCodeOwners"/> patterns never leave
    ///     the directory, whatever the value. With <see cref="FollowDirectoryLinks"/>, a link of the directory can still
    ///     lead outside it.
    /// </remarks>
    public bool StayInDirectory { get; set; }
}
