using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Serialization.Converters;

namespace Meziantou.Framework.Yaml.Serialization.References;

/// <summary>
/// Replaces the merge keys of an anchored mapping with the entries they provide, so an object that merges the mapping reads
/// them without replaying the mappings that it merges, the ones that those merge, and so on.
/// </summary>
/// <remarks>
/// Only the mappings whose entries and errors do not depend on where they are merged are expanded. The other ones, such as a
/// mapping that has duplicate keys, invalid merge keys, or anchors inside its values, are replayed as they are.
/// </remarks>
internal sealed class YamlMergedMappingExpander(YamlReferenceReader references, IEqualityComparer<string> keyComparer)
{
    private readonly YamlReferenceReader _references = references;

    public IEqualityComparer<string> KeyComparer { get; } = keyComparer;

    /// <summary>Gets the mapping with the entries that its merge keys provide.</summary>
    /// <returns>The mapping, or <see langword="null"/> when it must be replayed as it is.</returns>
    public ExpandedMapping? Expand(YamlReferenceReader.NodeRecording recording)
    {
        if (!recording.IsMapping || !recording.IsComplete)
            return null;

        if (recording.Expansion is { } known && (known.AnchorVersion == ExpandedMapping.AnyAnchorVersion || known.AnchorVersion == _references.AnchorVersion) && Equals(known.KeyComparer, KeyComparer))
            return known.Mapping;

        // Until it is known, a mapping that merges itself, through an anchor that is declared twice, is not expanded
        recording.Expansion = new Expansion(Mapping: null, _references.AnchorVersion, KeyComparer);

        // The mappings of a chain expand each other
        ExpandedMapping? mapping = null;
        var hasAliases = true;
        if (System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            var index = 0;
            var walker = new Walker(this, recording.Events);
            mapping = walker.ReadMapping(ref index, recording.NodeCount);
            hasAliases = walker.HasAliases;
        }

        recording.Expansion = new Expansion(mapping, hasAliases ? _references.AnchorVersion : ExpandedMapping.AnyAnchorVersion, KeyComparer);
        return mapping;
    }

    private struct Walker(YamlMergedMappingExpander expander, List<ParsingEvent> events)
    {
        public bool HasAliases { get; private set; }

        /// <summary>Reads the mapping that starts at <paramref name="index"/>, which is then after its end.</summary>
        /// <param name="index">The index of the start of the mapping.</param>
        /// <param name="nodeCount">The number of nodes that replaying the mapping counts, without the ones of its aliases.</param>
        public ExpandedMapping? ReadMapping(ref int index, long nodeCount)
        {
            var start = index;
            var keys = new HashSet<string>(expander.KeyComparer);
            var depth = 1;

            // The entries are the events of the mapping until its first merge key
            List<ParsingEvent>? entries = null;
            HashSet<string>? providedKeys = null;
            var hasRepeatedKeys = false;

            index++;
            while (events[index] is not MappingEnd)
            {
                if (events[index] is not Scalar { Anchor: null } key)
                    return null;

                index++;
                if (key.Value == YamlMergeKey.Key && YamlMergeKey.IsMergeKeyNode(key.Tag, key.Style))
                {
                    if (entries is null)
                    {
                        entries = events.GetRange(start, index - 1 - start);
                        providedKeys = new HashSet<string>(keys, expander.KeyComparer);
                    }

                    if (events[index] is SequenceStart { Anchor: null })
                    {
                        index++;
                        while (events[index] is not SequenceEnd)
                        {
                            if (!TryMerge(ref index, parentDepth: 2, entries, providedKeys!, ref hasRepeatedKeys, ref nodeCount, ref depth))
                                return null;
                        }

                        depth = Math.Max(depth, 2);
                        index++;
                    }
                    else if (!TryMerge(ref index, parentDepth: 1, entries, providedKeys!, ref hasRepeatedKeys, ref nodeCount, ref depth))
                    {
                        return null;
                    }

                    continue;
                }

                // How a duplicate key is handled depends on the options and on the errors of its values
                if (!keys.Add(key.Value))
                    return null;

                // The key replaces the one that a merge key provided, whose value is read first
                if (providedKeys is not null && !providedKeys.Add(key.Value))
                {
                    hasRepeatedKeys = true;
                }

                var valueStart = index;
                if (!TryReadValue(ref index, ref depth))
                    return null;

                if (entries is not null)
                {
                    entries.Add(key);
                    for (var i = valueStart; i < index; i++)
                    {
                        entries.Add(events[i]);
                    }
                }
            }

            index++;
            if (entries is null)
                return new ExpandedMapping(events, start, index, HasMergeKeys: false, HasRepeatedKeys: false, nodeCount, depth);

            entries.Add(events[index - 1]);

            // An entry with a scalar has two events. The other ones take more memory.
            if (!expander._references.TryReserveMergedEntries(entries.Count / 2))
                return null;

            return new ExpandedMapping(entries, Start: 0, entries.Count, HasMergeKeys: true, hasRepeatedKeys, nodeCount, depth);
        }

        private bool TryMerge(ref int index, int parentDepth, List<ParsingEvent> entries, HashSet<string> providedKeys, ref bool hasRepeatedKeys, ref long nodeCount, ref int depth)
        {
            ExpandedMapping? merged;
            switch (events[index])
            {
                case MappingStart { Anchor: null }:
                    // The nodes of the mapping are already counted with the ones of the mapping that contains it
                    merged = ReadMapping(ref index, nodeCount: 0);
                    break;

                case AnchorAlias alias:
                    HasAliases = true;
                    index++;

                    // The reader looks for a scalar first
                    merged = expander._references.TryResolveScalar(alias.Value, out _) || expander._references.GetNodeAnchor(alias.Value) is not { } recording ? null : expander.Expand(recording);
                    break;

                default:
                    return false;
            }

            if (merged is null)
                return false;

            nodeCount += merged.NodeCount;
            if (nodeCount > expander._references.MaxReplayedNodeCount)
                return false;

            depth = Math.Max(depth, parentDepth + merged.Depth);

            // A key that the mapping, or an earlier merge, provided keeps its value. A key that the merged mapping provides
            // several times replaces its own values.
            var addedKeys = merged.HasRepeatedKeys ? new HashSet<string>(expander.KeyComparer) : null;
            var i = merged.Start + 1;
            while (i < merged.End - 1)
            {
                var key = ((Scalar)merged.Events[i]).Value;
                var end = GetEnd(merged.Events, i + 1);
                var isAdded = providedKeys.Add(key);
                if (isAdded)
                {
                    addedKeys?.Add(key);
                }
                else if (addedKeys is not null && addedKeys.Contains(key))
                {
                    isAdded = true;
                    hasRepeatedKeys = true;
                }

                if (isAdded)
                {
                    for (var j = i; j < end; j++)
                    {
                        entries.Add(merged.Events[j]);
                    }
                }

                i = end;
            }

            return true;
        }

        // A value is read later than it was, and without the values that it follows: it must not depend on them
        private bool TryReadValue(ref int index, ref int depth)
        {
            if (events[index] is AnchorAlias alias)
            {
                HasAliases = true;
                index++;
                return expander._references.TryResolveScalar(alias.Value, out var scalar) && YamlReferenceReader.GetTextCost(scalar) == 0;
            }

            var level = 0;
            do
            {
                var current = events[index++];
                if (current is not (NodeEvent { Anchor: null } or MappingEnd or SequenceEnd))
                    return false;

                level += current.NestingIncrease;
                depth = Math.Max(depth, 1 + level);
            }
            while (level > 0);

            return true;
        }

        private static int GetEnd(List<ParsingEvent> events, int index)
        {
            var level = 0;
            do
            {
                level += events[index++].NestingIncrease;
            }
            while (level > 0);

            return index;
        }
    }

    /// <summary>A mapping without merge keys, that provides the entries of a mapping that can have some.</summary>
    /// <param name="Events">The events that contain the ones of the mapping.</param>
    /// <param name="Start">The index of the start of the mapping.</param>
    /// <param name="End">The index that follows the end of the mapping.</param>
    /// <param name="HasMergeKeys">Whether the original mapping has merge keys.</param>
    /// <param name="HasRepeatedKeys">Whether a key can replace the one that a merge key provided.</param>
    /// <param name="NodeCount">The number of nodes that are replayed to read the original mapping, with the ones of its own aliases.</param>
    /// <param name="Depth">The number of nested levels of the original mapping, with the ones of its own aliases.</param>
    internal sealed record ExpandedMapping(List<ParsingEvent> Events, int Start, int End, bool HasMergeKeys, bool HasRepeatedKeys, long NodeCount, int Depth)
    {
        /// <summary>The version of the expansion of a mapping that has no aliases, which never changes.</summary>
        public const int AnyAnchorVersion = -1;
    }

    /// <param name="Mapping">The mapping, or <see langword="null"/> when it must be replayed as it is.</param>
    /// <param name="AnchorVersion">The <see cref="YamlReferenceReader.AnchorVersion"/> when the mapping was expanded.</param>
    /// <param name="KeyComparer">The comparer of the keys of the mapping.</param>
    internal sealed record Expansion(ExpandedMapping? Mapping, int AnchorVersion, IEqualityComparer<string> KeyComparer);
}
