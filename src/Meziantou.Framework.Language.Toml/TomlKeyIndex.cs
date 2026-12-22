namespace Meziantou.Framework.Language.Toml;

/// <summary>The values of a document by the full key that defines them.</summary>
/// <remarks>
/// A key is found one name at a time from the names before it, so a header is read once whatever the number of pairs under
/// it, and building the index is linear in the size of the document.
/// </remarks>
internal sealed class TomlKeyIndex
{
    private const int Root = 0;

    // The number of a key, from the number of the key in front of its last name, and that name.
    private readonly Dictionary<(int Prefix, string Name), int> _keys = [];

    // The first value each key has, by the number of the key.
    private readonly List<TomlValueSyntax?> _values = [null];

    public TomlKeyIndex(TomlDocumentSyntax document)
    {
        var header = Root;
        var pending = new Stack<(TomlPropertySyntax Property, int Prefix)>();
        foreach (var entry in document.Entries)
        {
            switch (entry)
            {
                case TomlTableSyntax table:
                    header = GetOrAdd(Root, table.Key);
                    break;

                case TomlPropertySyntax property:
                    // The same order as TomlDocumentSyntax.GetKeyValues, as the first value of a key is the one kept
                    pending.Push((property, header));
                    while (pending.TryPop(out var item))
                    {
                        var key = GetOrAdd(item.Prefix, item.Property.Key);
                        var value = item.Property.Value;
                        _values[key] ??= value;
                        if (value is TomlInlineTableSyntax inlineTable)
                        {
                            var properties = inlineTable.Properties;
                            for (var i = properties.Count - 1; i >= 0; i--)
                            {
                                pending.Push((properties[i], key));
                            }
                        }
                    }

                    break;
            }
        }
    }

    public TomlValueSyntax? GetValue(ReadOnlySpan<string> names)
    {
        var key = Root;
        foreach (var name in names)
        {
            if (!_keys.TryGetValue((key, name), out key))
                return null;
        }

        return _values[key];
    }

    private int GetOrAdd(int prefix, TomlKeySyntax key)
    {
        foreach (var name in key.Names)
        {
            if (!_keys.TryGetValue((prefix, name), out var next))
            {
                next = _values.Count;
                _values.Add(null);
                _keys.Add((prefix, name), next);
            }

            prefix = next;
        }

        return prefix;
    }
}
