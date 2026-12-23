using System.Text;

namespace Meziantou.Framework.CodeOwners;

/// <summary>
/// Represents a single line of a CODEOWNERS file, associating a file pattern with its owners.
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.CodeOwners.Tests/CodeOwnersParserTests.cs" ref:region="CodeOwnersEntry_Example" ref:dedent="true">
/// // Parse a CODEOWNERS file
/// var file = CodeOwnersFile.Parse("*.js @user1 @user2", CodeOwnersDialect.GitLab);
/// var entry = file.Entries[0];
/// Assert.Equal("*.js", entry.Pattern);
/// Assert.Equal(["@user1", "@user2"], entry.Owners.Select(owner =&gt; owner.ToString()));
/// </code>
/// </example>
/// </summary>
/// <remarks>Entries are returned in the order they appear in the file. CODEOWNERS resolution is last-match-wins, so the last entry whose <see cref="Pattern"/> matches a path owns it.</remarks>
public sealed class CodeOwnersEntry : IEquatable<CodeOwnersEntry>
{
    private readonly CodeOwnersDialect _dialect;

    // The text to write instead of the list of owners, when reading this list back does not give the same owners
    private readonly string? _ownersText;
    private CodeOwnersPatternMatcher? _matcher;

    internal CodeOwnersEntry(string pattern, string escapedPattern, IReadOnlyList<CodeOwner> owners, CodeOwnersSection? section, CodeOwnersDialect dialect, string? ownersText = null)
    {
        Pattern = pattern;
        EscapedPattern = escapedPattern;
        Owners = owners;
        Section = section;
        _dialect = dialect;
        _ownersText = ownersText;
    }

    /// <summary>Gets the file pattern (e.g., "*.js", "/docs/*", or "*") that this entry applies to, without its escape characters.</summary>
    public string Pattern { get; }

    /// <summary>Gets the file pattern as written in the file, with its escape characters.</summary>
    internal string EscapedPattern { get; }

    /// <summary>Gets the owners of the pattern. Empty when the entry explicitly leaves the pattern unowned, and for an exclusion: GitLab ignores the text that follows it.</summary>
    public IReadOnlyList<CodeOwner> Owners { get; }

    /// <summary>Gets the section this entry belongs to, or null if not part of a section.</summary>
    public CodeOwnersSection? Section { get; }

    /// <summary>Gets a value indicating whether this entry belongs to an optional section: the owners are requested for review, but their approval is not required.</summary>
    /// <remarks>
    /// GitLab merges the sections that have the same name, ignoring case. When an entry of the merged section is written under a header that is not optional,
    /// the merged section is required: the value is <see langword="false"/>, even when the <see cref="CodeOwnersSection.IsOptional"/> of <see cref="Section"/> is <see langword="true"/>.
    /// </remarks>
    public bool IsOptional => Section is { IsOptional: true } && !IsMergedSectionRequired;

    /// <summary>Gets or sets a value indicating whether the section that GitLab merges <see cref="Section"/> into is required. It depends on the other entries of the file, so it is not part of the value of the entry.</summary>
    internal bool IsMergedSectionRequired { get; set; }

    /// <summary>Gets a value indicating whether the entry is a GitLab exclusion: its pattern starts with an unescaped <c>!</c>.</summary>
    /// <remarks>
    /// A path that matches an exclusion of a section has no owners in this section, whatever the order of the entries, unless a later entry of the section replaces the exclusion because it has the same pattern.
    /// The <see cref="Pattern"/> of an exclusion keeps its leading <c>!</c>. The GitHub dialect has no exclusions: a <c>!</c> is an ordinary character.
    /// </remarks>
    public bool IsExclusion => CodeOwnersPatternMatcher.IsExclusion(EscapedPattern, _dialect);

    /// <summary>Determines whether the pattern of the entry matches the path of a file, as the host of the dialect does.</summary>
    /// <param name="path">The path of a file, relative to the root of the repository, with <c>/</c> as the separator. A leading <c>/</c> is ignored. The comparison is case-sensitive.</param>
    /// <returns><see langword="true"/> when the pattern matches <paramref name="path"/>; otherwise, <see langword="false"/>. For an exclusion, the pattern is read without its leading <c>!</c>.</returns>
    /// <remarks>
    /// This method ignores the other entries of the file. Use <see cref="CodeOwnersFile.FindEntries(string)"/> to find the entries that own a path,
    /// which applies the last-match-wins rule, the sections and the exclusions.
    /// </remarks>
    public bool IsMatch(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var span = path.AsSpan();
        if (span.StartsWith('/'))
        {
            span = span[1..];
        }

        var matcher = _matcher ??= CodeOwnersPatternMatcher.Create(EscapedPattern, _dialect);
        return matcher.IsMatch(span);
    }

    /// <summary>Returns the entry as written in a CODEOWNERS file: the pattern, with its escape characters, followed by the owners.</summary>
    /// <remarks>
    /// The section header is not part of the entry: parse the line after <see cref="CodeOwnersSection.ToString"/> to read the entry back.
    /// An entry without owners in a section that has default owners ends with a <c>#</c>, because GitLab gives the default owners to a pattern that nothing follows.
    /// </remarks>
    public override string ToString()
    {
        if (_dialect is CodeOwnersDialect.GitLab)
        {
            // With GitLab, a whitespace that follows a '\' is part of the pattern, so the owners can only be the default ones of the section
            if (EscapedPattern.EndsWith('\\', StringComparison.Ordinal))
                return EscapedPattern;

            // GitLab ignores the whitespace at the end of a line, even when it is escaped, and skips the lines made of whitespace
            if (IsExclusion || Owners.Count is 0)
                return char.IsWhiteSpace(EscapedPattern[^1]) || (!IsExclusion && Section is { HasDefaultOwners: true }) ? EscapedPattern + " #" : EscapedPattern;
        }

        if (Owners.Count is 0)
            return EscapedPattern;

        return EscapedPattern + " " + (_ownersText ?? string.Join(' ', Owners));
    }

    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as CodeOwnersEntry);

    /// <summary>Determines whether the entries have the same pattern as written in the file, the same owners in the same order, equal sections, and the same dialect.</summary>
    /// <param name="other">The entry to compare with this entry.</param>
    /// <returns><see langword="true"/> when the entries are equal; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// Equal entries match the same paths. The escape characters and the dialect take part in the comparison because <see cref="IsMatch(string)"/> depends on them:
    /// entries with the same <see cref="Pattern"/> are different when their patterns are not escaped the same way.
    /// </remarks>
    public bool Equals([NotNullWhen(true)] CodeOwnersEntry? other)
    {
        if (other is null)
            return false;

        if (ReferenceEquals(this, other))
            return true;

        // Pattern is not compared: it is the escaped pattern without its escape characters
        return string.Equals(EscapedPattern, other.EscapedPattern, StringComparison.Ordinal) &&
               _dialect == other._dialect &&
               Section == other.Section &&
               Owners.SequenceEqual(other.Owners);
    }

    public override int GetHashCode() => HashCode.Combine(EscapedPattern, _dialect, Owners.Count, Section);

    public static bool operator ==(CodeOwnersEntry? left, CodeOwnersEntry? right) => left is null ? right is null : left.Equals(right);
    public static bool operator !=(CodeOwnersEntry? left, CodeOwnersEntry? right) => !(left == right);
}
