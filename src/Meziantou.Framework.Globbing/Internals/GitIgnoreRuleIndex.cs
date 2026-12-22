namespace Meziantou.Framework.Globbing.Internals;

/// <summary>
///     Finds the last gitignore rule that matches a path without evaluating every rule. Most entries of a
///     <c>.gitignore</c> file are a name (<c>node_modules</c>, <c>[Bb]in/</c>), an extension (<c>*.log</c>,
///     <c>*.[Cc]ache</c>) or a prefix (<c>_ReSharper*/</c>), and such a rule can only match a path whose last segment
///     has one of those names, one of those extensions, or one of those first characters. Those rules are grouped by
///     name, by extension and by first character, so only the rules that can match are evaluated, still from the last
///     one to the first.
/// </summary>
internal sealed class GitIgnoreRuleIndex
{
    private readonly Glob[] _rules;
    private readonly bool[] _directoryOnly;
    private readonly int[] _otherRules;
    private readonly Dictionary<string, int[]>.AlternateLookup<ReadOnlySpan<char>> _rulesByName;
    private readonly Dictionary<string, int[]>.AlternateLookup<ReadOnlySpan<char>> _rulesByExtension;
    private readonly Dictionary<char, int[]> _rulesByFirstCharacter;

    // Whether the keys are compared ignoring the case, as the rules are
    private readonly bool _ignoreCase;

    public GitIgnoreRuleIndex(Glob[] rules, bool ignoreCase)
    {
        _rules = rules;
        _ignoreCase = ignoreCase;
        _directoryOnly = new bool[rules.Length];

        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var otherRules = new List<int>();
        var rulesByName = new Dictionary<string, List<int>>(comparer);
        var rulesByExtension = new Dictionary<string, List<int>>(comparer);
        var rulesByFirstCharacter = new Dictionary<char, List<int>>();
        for (var i = 0; i < rules.Length; i++)
        {
            var (kind, keys, directoryOnly) = GlobRuleClassifier.Classify(rules[i]);
            _directoryOnly[i] = directoryOnly;
            switch (kind)
            {
                case GlobRuleKind.Name:
                    foreach (var key in keys!)
                    {
                        Add(rulesByName, key, i);
                    }

                    break;

                case GlobRuleKind.Extension:
                    foreach (var key in keys!)
                    {
                        Add(rulesByExtension, key, i);
                    }

                    break;

                case GlobRuleKind.FirstCharacter:
                    foreach (var key in keys!)
                    {
                        Add(rulesByFirstCharacter, ignoreCase ? IgnoreCaseCharacterRange.GetCaseKey(key[0]) : key[0], i);
                    }

                    break;

                default:
                    otherRules.Add(i);
                    break;
            }
        }

        _otherRules = [.. otherRules];
        _rulesByName = ToArrays(rulesByName, comparer).GetAlternateLookup<ReadOnlySpan<char>>();
        _rulesByExtension = ToArrays(rulesByExtension, comparer).GetAlternateLookup<ReadOnlySpan<char>>();
        _rulesByFirstCharacter = ToArrays(rulesByFirstCharacter, comparer: null);

        static void Add<TKey>(Dictionary<TKey, List<int>> dictionary, TKey key, int index)
            where TKey : notnull
        {
            if (!dictionary.TryGetValue(key, out var list))
            {
                list = [];
                dictionary.Add(key, list);
            }

            // A rule may give the same key twice, such as '[aa]', and must be evaluated once
            if (list.Count == 0 || list[^1] != index)
            {
                list.Add(index);
            }
        }

        static Dictionary<TKey, int[]> ToArrays<TKey>(Dictionary<TKey, List<int>> dictionary, IEqualityComparer<TKey>? comparer)
            where TKey : notnull
        {
            var result = new Dictionary<TKey, int[]>(dictionary.Count, comparer);
            foreach (var (key, value) in dictionary)
            {
                result.Add(key, [.. value]);
            }

            return result;
        }
    }

    /// <summary>Returns the mode of the last rule that matches the path, or <see langword="null"/> when no rule matches it.</summary>
    public GlobMode? GetLastMatch(ReadOnlySpan<char> directory, ReadOnlySpan<char> filename, PathItemType? itemType)
    {
        // Read the path as the rules read it, so the last segment and the kind of item are the ones they see
        var pathReader = new PathReader(directory, filename, itemType);
        var isDirectory = pathReader.IsDirectory;
        pathReader.ConsumeToLastSegment();
        var name = pathReader.CurrentText;

        ReadOnlySpan<int> nameRules = _rulesByName.TryGetValue(name, out var byName) ? byName : [];
        ReadOnlySpan<int> extensionRules = [];
        var dotIndex = name.LastIndexOf('.');
        if (dotIndex >= 0 && _rulesByExtension.TryGetValue(name[(dotIndex + 1)..], out var byExtension))
        {
            extensionRules = byExtension;
        }

        ReadOnlySpan<int> firstCharacterRules = [];
        if (!name.IsEmpty && _rulesByFirstCharacter.TryGetValue(_ignoreCase ? IgnoreCaseCharacterRange.GetCaseKey(name[0]) : name[0], out var byFirstCharacter))
        {
            firstCharacterRules = byFirstCharacter;
        }

        ReadOnlySpan<int> otherRules = _otherRules;

        // The lists are sorted, so merge them from the end to evaluate the rules from the last one
        var otherIndex = otherRules.Length - 1;
        var nameIndex = nameRules.Length - 1;
        var extensionIndex = extensionRules.Length - 1;
        var firstCharacterIndex = firstCharacterRules.Length - 1;
        while (true)
        {
            var ruleIndex = -1;
            var source = 0;
            if (otherIndex >= 0)
            {
                ruleIndex = otherRules[otherIndex];
                source = 1;
            }

            if (nameIndex >= 0 && nameRules[nameIndex] > ruleIndex)
            {
                ruleIndex = nameRules[nameIndex];
                source = 2;
            }

            if (extensionIndex >= 0 && extensionRules[extensionIndex] > ruleIndex)
            {
                ruleIndex = extensionRules[extensionIndex];
                source = 3;
            }

            if (firstCharacterIndex >= 0 && firstCharacterRules[firstCharacterIndex] > ruleIndex)
            {
                ruleIndex = firstCharacterRules[firstCharacterIndex];
                source = 4;
            }

            switch (source)
            {
                case 0:
                    return null;
                case 1:
                    otherIndex--;
                    break;
                case 2:
                    nameIndex--;
                    break;
                case 3:
                    extensionIndex--;
                    break;
                default:
                    firstCharacterIndex--;
                    break;
            }

            // A rule ending with a '/' only matches a directory
            if (_directoryOnly[ruleIndex] && !isDirectory)
                continue;

            var rule = _rules[ruleIndex];
            if (rule.IsMatchCore(directory, filename, itemType))
                return rule.Mode;
        }
    }
}
