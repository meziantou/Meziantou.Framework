namespace Meziantou.Framework.CodeOwners;

/// <summary>The sections of a GitLab file, as GitLab merges them: the sections that have the same name, ignoring case, are one section.</summary>
internal sealed class GitLabSections
{
    private readonly bool[]? _replacedEntries;

    private GitLabSections(int[] entrySectionIndices, int count, bool[]? replacedEntries)
    {
        EntrySectionIndices = entrySectionIndices;
        Count = count;
        _replacedEntries = replacedEntries;
    }

    /// <summary>Gets the index of the merged section of each entry. The default section is the first one, and the other ones are in the order of their first header.</summary>
    public int[] EntrySectionIndices { get; }

    /// <summary>Gets the number of merged sections.</summary>
    public int Count { get; }

    /// <summary>Determines whether a later entry of the merged section has the same normalized pattern: GitLab only keeps the last one, whether they are exclusions or not.</summary>
    public bool IsReplaced(int entryIndex) => _replacedEntries is not null && _replacedEntries[entryIndex];

    /// <summary>Creates the sections, and sets <see cref="CodeOwnersEntry.IsMergedSectionRequired"/> on the entries.</summary>
    public static GitLabSections Create(List<CodeOwnersEntry> entries, List<int> entrySectionIndices, int count)
    {
        var sectionIndices = entrySectionIndices.ToArray();
        var hasExclusion = false;
        var hasOptionalSection = false;
        foreach (var entry in entries)
        {
            hasExclusion |= entry.IsExclusion;
            hasOptionalSection |= entry.Section is { IsOptional: true };
        }

        // Without exclusions, the last match of a section wins, so a replaced entry never does. It only counts to know whether the section is optional.
        if (!hasExclusion && !hasOptionalSection)
            return new GitLabSections(sectionIndices, count, replacedEntries: null);

        var replacedEntries = new bool[entries.Count];
        var requiredSections = new bool[count];
        var patterns = new HashSet<(int SectionIndex, string Pattern)>();
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (!patterns.Add((sectionIndices[i], CodeOwnersPatternMatcher.NormalizeGitLabPattern(entry.EscapedPattern))))
            {
                replacedEntries[i] = true;
            }
            else if (entry.Section is not { IsOptional: true })
            {
                requiredSections[sectionIndices[i]] = true;
            }
        }

        for (var i = 0; i < entries.Count; i++)
        {
            entries[i].IsMergedSectionRequired = requiredSections[sectionIndices[i]];
        }

        return new GitLabSections(sectionIndices, count, replacedEntries);
    }
}
