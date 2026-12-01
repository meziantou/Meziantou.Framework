using System.Runtime.InteropServices;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>
/// Applies <see cref="YamlSerializerOptions.DuplicateKeyHandling"/> to the entries of a type read as a mapping with two
/// entries, such as <see cref="KeyValuePair{TKey, TValue}"/>.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct YamlPairEntries
{
    private readonly YamlReader _reader;
    private readonly HashSet<string>? _seenKeys;

    public YamlPairEntries(YamlReader reader)
    {
        _reader = reader;
        _seenKeys = reader.Options.DuplicateKeyHandling is YamlDuplicateKeyHandling.LastWins ? null : reader.RentPropertyNameKeySet();
    }

    /// <summary>Skips the value of an entry whose key was already read. The reader is on the value.</summary>
    /// <returns><see langword="true"/> when the entry is a duplicate whose value is skipped.</returns>
    /// <exception cref="YamlException">The entry is a duplicate, which the options do not accept.</exception>
    public bool SkipDuplicate(string name)
    {
        if (_seenKeys is null || _seenKeys.Add(name))
            return false;

        if (_reader.Options.DuplicateKeyHandling is YamlDuplicateKeyHandling.Error)
            throw YamlThrowHelper.ThrowDuplicateMappingKey(_reader, name);

        _reader.Skip();
        return true;
    }

    public void Complete() => _reader.ReturnPropertyNameKeySet(_seenKeys);
}
