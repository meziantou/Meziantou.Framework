using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Finds whether one of the patterns of a collection matches a path without evaluating every pattern. The patterns
///     are grouped by the name, the extension or the first character of the last segment of the paths they match, or by
///     the name of a directory these paths hold, so only the patterns of the groups of a path are evaluated.
/// </summary>
/// <remarks>
///     The keys are compared ignoring the case, whatever the options of the patterns: a group may then hold a pattern that
///     does not match the path, but never misses one that does.
/// </remarks>
internal sealed class GlobSetIndex
{
    // Below this number of patterns, evaluating all of them is as fast as looking up the groups
    private const int MinimumIndexedPatternCount = 5;

    private readonly IGlobEvaluatable[] _others;
    private readonly Dictionary<string, Glob[]>.AlternateLookup<ReadOnlySpan<char>>? _byName;
    private readonly Dictionary<string, Glob[]>.AlternateLookup<ReadOnlySpan<char>>? _byExtension;
    private readonly Dictionary<string, DirectoryNameGroup>.AlternateLookup<ReadOnlySpan<char>>? _byDirectoryName;
    private readonly Dictionary<char, Glob[]>? _byFirstCharacter;

    public GlobSetIndex(IGlobEvaluatable[] globs)
    {
        if (globs.Length < MinimumIndexedPatternCount)
        {
            _others = globs;
            return;
        }

        var others = new List<IGlobEvaluatable>();
        var byName = new Dictionary<string, List<Glob>>(StringComparer.OrdinalIgnoreCase);
        var byExtension = new Dictionary<string, List<Glob>>(StringComparer.OrdinalIgnoreCase);
        var byDirectoryName = new Dictionary<string, List<Glob>>(StringComparer.OrdinalIgnoreCase);
        var byFirstCharacter = new Dictionary<char, List<Glob>>();
        foreach (var item in globs)
        {
            // The segments of the path are read with the separators of the platform. A union has no segment of its own.
            if (item is not Glob { UsesPlatformSeparators: true } glob || glob._segments.Length == 0)
            {
                others.Add(item);
                continue;
            }

            var (kind, keys, _) = GlobRuleClassifier.Classify(glob);
            switch (kind)
            {
                case GlobRuleKind.Name:
                    foreach (var key in keys!)
                    {
                        Add(byName, key, glob);
                    }

                    break;

                case GlobRuleKind.Extension:
                    foreach (var key in keys!)
                    {
                        Add(byExtension, key, glob);
                    }

                    break;

                case GlobRuleKind.FirstCharacter:
                    foreach (var key in keys!)
                    {
                        Add(byFirstCharacter, IgnoreCaseCharacterRange.GetCaseKey(key[0]), glob);
                    }

                    break;

                default:
                    if (GlobRuleClassifier.GetRequiredSegmentName(glob) is { } name)
                    {
                        Add(byDirectoryName, name, glob);
                    }
                    else
                    {
                        others.Add(glob);
                    }

                    break;
            }
        }

        _others = [.. others];
        _byName = CreateLookup(byName);
        _byExtension = CreateLookup(byExtension);
        if (byDirectoryName.Count > 0)
        {
            var groups = new Dictionary<string, DirectoryNameGroup>(byDirectoryName.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, items) in byDirectoryName)
            {
                groups.Add(name, new DirectoryNameGroup(groups.Count, [.. items]));
            }

            _byDirectoryName = groups.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        if (byFirstCharacter.Count > 0)
        {
            _byFirstCharacter = byFirstCharacter.ToDictionary(item => item.Key, item => item.Value.ToArray());
        }

        static void Add<TKey>(Dictionary<TKey, List<Glob>> dictionary, TKey key, Glob glob)
            where TKey : notnull
        {
            if (!dictionary.TryGetValue(key, out var list))
            {
                list = [];
                dictionary.Add(key, list);
            }

            // A pattern may give the same key twice, such as '[Bb]in'
            if (list.Count == 0 || !ReferenceEquals(list[^1], glob))
            {
                list.Add(glob);
            }
        }

        static Dictionary<string, Glob[]>.AlternateLookup<ReadOnlySpan<char>>? CreateLookup(Dictionary<string, List<Glob>> dictionary)
        {
            if (dictionary.Count == 0)
                return null;

            return dictionary.ToDictionary(item => item.Key, item => item.Value.ToArray(), StringComparer.OrdinalIgnoreCase).GetAlternateLookup<ReadOnlySpan<char>>();
        }
    }

    /// <summary>Determines whether one of the patterns matches the path.</summary>
    public bool IsMatch(ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType? itemType)
    {
        if (_byName is not null || _byExtension is not null || _byFirstCharacter is not null)
        {
            var pathReader = new PathReader(directory, filename, itemType);
            pathReader.ConsumeToLastSegment();
            var name = pathReader.CurrentText;
            if (_byName is { } byName && byName.TryGetValue(name, out var nameGlobs) && IsAnyMatch(nameGlobs, directory, filename, itemType))
                return true;

            if (_byExtension is { } byExtension)
            {
                var dotIndex = name.LastIndexOf('.');
                if (dotIndex >= 0 && byExtension.TryGetValue(name[(dotIndex + 1)..], out var extensionGlobs) && IsAnyMatch(extensionGlobs, directory, filename, itemType))
                    return true;
            }

            if (_byFirstCharacter is not null && !name.IsEmpty && _byFirstCharacter.TryGetValue(IgnoreCaseCharacterRange.GetCaseKey(name[0]), out var firstCharacterGlobs) && IsAnyMatch(firstCharacterGlobs, directory, filename, itemType))
                return true;
        }

        if (_byDirectoryName is { } byDirectoryName)
        {
            // A name that the path holds several times gives the same patterns, which are evaluated once
            var evaluatedGroups = default(EvaluatedGroups);
            var pathReader = new PathReader(directory, filename, itemType);
            while (!pathReader.IsEndOfPath)
            {
                if (byDirectoryName.TryGetValue(pathReader.CurrentSegment, out var group) && evaluatedGroups.TryAdd(group.Index) && IsAnyMatch(group.Globs, directory, filename, itemType))
                    return true;

                pathReader.ConsumeSegment();
            }
        }

        foreach (var glob in _others)
        {
            if (glob.IsMatch(directory, filename, itemType))
                return true;
        }

        return false;

        static bool IsAnyMatch(Glob[] globs, ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType? itemType)
        {
            foreach (var glob in globs)
            {
                if (glob.IsMatchCore(directory, filename, itemType))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    ///     Returns the strongest result of <see cref="Glob.MatchesDirectoryContent(ReadOnlySpan{char}, ReadOnlySpan{char})"/>
    ///     among the patterns. A pattern that is grouped by the last segment of the paths never matches the whole content
    ///     of a directory, so only the other ones are evaluated.
    /// </summary>
    /// <param name="folderPath">The parent of the directory, or the whole path of the directory.</param>
    /// <param name="filename">The name of the directory, or an empty span when <paramref name="folderPath"/> holds the whole path.</param>
    /// <param name="mustMatchFiles">Whether the patterns that only match directories are skipped.</param>
    /// <param name="mustMatchDirectories">Whether the patterns that only match files are skipped.</param>
    public DirectoryContentMatch MatchesDirectoryContent(ReadOnlySpan<char> folderPath, ReadOnlySpan<char> filename, bool mustMatchFiles, bool mustMatchDirectories)
    {
        var result = DirectoryContentMatch.None;
        foreach (var item in _others)
        {
            if (item is Glob glob)
            {
                Evaluate(glob, folderPath, filename, ref result);
                if (result is DirectoryContentMatch.All)
                    return result;
            }
        }

        if (_byDirectoryName is { } byDirectoryName)
        {
            var evaluatedGroups = default(EvaluatedGroups);
            var pathReader = new PathReader(folderPath, filename, PathItemType.Directory);
            while (!pathReader.IsEndOfPath)
            {
                if (byDirectoryName.TryGetValue(pathReader.CurrentSegment, out var group) && evaluatedGroups.TryAdd(group.Index))
                {
                    foreach (var glob in group.Globs)
                    {
                        Evaluate(glob, folderPath, filename, ref result);
                        if (result is DirectoryContentMatch.All)
                            return result;
                    }
                }

                pathReader.ConsumeSegment();
            }
        }

        return result;

        void Evaluate(Glob glob, ReadOnlySpan<char> folderPath, ReadOnlySpan<char> filename, ref DirectoryContentMatch result)
        {
            // The pattern must match every kind of item the caller looks for
            if ((mustMatchFiles && glob.MatchType is GlobMatchType.Directory) || (mustMatchDirectories && glob.MatchType is GlobMatchType.File))
                return;

            var match = glob.MatchesDirectoryContent(folderPath, filename);
            if (match > result)
            {
                result = match;
            }
        }
    }

    /// <summary>The patterns that require a path segment with a given name.</summary>
    /// <param name="Index">The index of the group among the groups.</param>
    /// <param name="Globs">The patterns.</param>
    private sealed record DirectoryNameGroup(int Index, Glob[] Globs);

    /// <summary>The groups of patterns that were already evaluated for a path.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct EvaluatedGroups
    {
        private ulong _first;

        // Only allocated for the groups that do not fit in the first field
        private HashSet<int>? _others;

        /// <summary>Adds the group, and returns whether it was not evaluated yet.</summary>
        public bool TryAdd(int index)
        {
            if (index >= 64)
                return (_others ??= []).Add(index);

            var mask = 1UL << index;
            if ((_first & mask) != 0)
                return false;

            _first |= mask;
            return true;
        }
    }
}
