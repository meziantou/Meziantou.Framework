#nullable enable // The file is embedded in the source generator, so we need to enable nullable reference types to avoid warnings in the generated code.
namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>
/// The keys of a mapping that a merge key merges into an object, to find which ones provide a value: a merged mapping is a
/// mapping of its own, so its duplicate keys are handled like the ones of any mapping, and its keys win over the ones
/// that its own merge keys provide, wherever they are.
/// </summary>
/// <remarks>
/// A mapping whose merge keys are replaced with the entries they provide has no duplicate keys: a key that is repeated
/// replaces the one that a merge key provided, as the last duplicate key does.
/// </remarks>
/// <param name="reader">The reader of the mapping.</param>
/// <param name="explicitKeys">
/// The keys whose value the merge must not replace: the explicit keys of the object, and the keys an earlier mapping of
/// the merge provided. The keys the mapping provides are added to the set.
/// </param>
/// <param name="duplicateKeyHandling">How the duplicate keys of the mapping are handled.</param>
/// <param name="parent">The keys of the mapping whose merge key merges this mapping, when it is a merged mapping too.</param>
[Microsoft.CodeAnalysis.Embedded]
internal sealed class YamlMergedMappingKeys(
    YamlReader reader,
    global::System.Collections.Generic.HashSet<string> explicitKeys,
    YamlDuplicateKeyHandling duplicateKeyHandling,
    YamlMergedMappingKeys? parent)
{
    // Null when a key that is repeated replaces the previous one
    private readonly global::System.Collections.Generic.HashSet<string>? _keys = duplicateKeyHandling == YamlDuplicateKeyHandling.LastWins || reader.IsMergedMappingExpanded ? null : reader.RentKeySet(explicitKeys.Comparer);

    // The keys whose current value can be replaced by a key of the mapping
    private global::System.Collections.Generic.HashSet<string>? _replaceableKeys;

    /// <summary>Adds a key of the mapping.</summary>
    /// <param name="key">The key, whose value the reader is positioned on.</param>
    /// <returns><see langword="true"/> to read the value of the key; <see langword="false"/> to skip it.</returns>
    /// <exception cref="YamlException">The key is a duplicate of another key of the mapping, and duplicate keys are errors.</exception>
    public bool Add(string key)
    {
        if (_keys is not null && !_keys.Add(key))
        {
            if (duplicateKeyHandling == YamlDuplicateKeyHandling.Error)
            {
                throw YamlThrowHelper.ThrowDuplicateMappingKey(reader, key);
            }

            return false;
        }

        if (!explicitKeys.Add(key))
        {
            return _replaceableKeys is not null && _replaceableKeys.Contains(key);
        }

        if (parent is not null || _keys is null)
        {
            AddReplaceableKey(key);
        }

        return true;
    }

    /// <summary>Ends the mapping: the keys of the mapping that merges it win over the ones it provided.</summary>
    public void Complete()
    {
        if (parent is not null && _replaceableKeys is not null)
        {
            foreach (var key in _replaceableKeys)
            {
                parent.AddReplaceableKey(key);
            }
        }

        reader.ReturnKeySet(_keys);
        reader.ReturnKeySet(_replaceableKeys);
    }

    private void AddReplaceableKey(string key)
    {
        _replaceableKeys ??= reader.RentKeySet(explicitKeys.Comparer);
        _replaceableKeys.Add(key);
    }
}
