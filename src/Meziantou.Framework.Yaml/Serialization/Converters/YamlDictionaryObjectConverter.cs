namespace Meziantou.Framework.Yaml.Serialization.Converters;

internal sealed class YamlDictionaryObjectConverter : YamlConverter<Dictionary<string, object?>?>
{
    public static YamlDictionaryObjectConverter Instance { get; } = new();

    public override bool CanPopulate(Type typeToConvert) => typeToConvert == typeof(Dictionary<string, object>);

    public override object? Populate(YamlReader reader, Type typeToConvert, object existingValue)
    {
        ArgumentNullException.ThrowIfNull(existingValue);
        if (existingValue is not Dictionary<string, object?> dictionary)
        {
            throw new InvalidOperationException($"Existing value for '{typeToConvert}' must be a '{typeof(Dictionary<string, object>)}'.");
        }

        return PopulateDictionary(reader, dictionary);
    }

    public override Dictionary<string, object?>? Read(YamlReader reader)
    {
        if (reader.TryReadAlias(out var rootAliasValue))
        {
            return (Dictionary<string, object?>)rootAliasValue!;
        }

        if (reader.TokenType == YamlTokenType.Alias)
        {
            throw new YamlException(reader.SourceName, reader.Start, reader.End, "Aliases are not supported when deserializing into a dictionary unless ReferenceHandling is Preserve.");
        }

        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return null;
        }

        if (reader.TokenType != YamlTokenType.StartMapping)
        {
            throw YamlThrowHelper.ThrowExpectedMapping(reader);
        }

        var anchor = reader.Anchor;
        reader.Read();

        var options = reader.Options;
        var comparer = options.PropertyNameCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var dict = new Dictionary<string, object?>(comparer);
        var mergeEnabled = YamlMergeKey.IsEnabled(options);
        // The keys of the mapping, for its duplicates and its merge keys. The keys that a merge key must not replace only get
        // a set of their own when the mapping has a merge key.
        HashSet<string>? seenKeys = mergeEnabled || options.DuplicateKeyHandling != YamlDuplicateKeyHandling.LastWins ? reader.RentPropertyNameKeySet() : null;
        HashSet<string>? explicitKeys = null;
        if (reader.ReferenceReader is not null && anchor is not null)
        {
            reader.ReferenceReader.Register(anchor, dict);
        }

        while (reader.TokenType != YamlTokenType.EndMapping)
        {
            if (reader.TokenType != YamlTokenType.Scalar)
            {
                throw YamlThrowHelper.ThrowExpectedScalarKey(reader);
            }

            var isMergeKey = YamlMergeKey.IsMergeKey(reader);
            var key = reader.ScalarValue ?? string.Empty;
            reader.Read();

            if (isMergeKey)
            {
                explicitKeys ??= reader.CopyPropertyNameKeySet(seenKeys!);
                ReadAndApplyMerge(reader, dict, explicitKeys);
                continue;
            }

            explicitKeys?.Add(key);

            var wasSeen = seenKeys is not null && !seenKeys.Add(key);
            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.Error)
            {
                throw YamlThrowHelper.ThrowDuplicateMappingKey(reader, key);
            }

            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.FirstWins)
            {
                reader.Skip();
                continue;
            }

            var value = reader.GetConverter(typeof(object)).Read(reader, typeof(object));
            dict[key] = value;
        }

        reader.ReturnPropertyNameKeySet(seenKeys);
        reader.ReturnPropertyNameKeySet(explicitKeys);

        reader.Read();
        return dict;
    }

    public override void Write(YamlWriter writer, Dictionary<string, object?>? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (writer.TryWriteReference(value))
        {
            return;
        }

        writer.WriteStartMapping();
        foreach (var pair in value)
        {
            writer.WriteDictionaryPropertyName(pair.Key);
            writer.GetConverter(typeof(object)).Write(writer, pair.Value);
        }
        writer.WriteEndMapping();
    }

    private void ReadAndApplyMerge(YamlReader reader, Dictionary<string, object?> dictionary, HashSet<string>? explicitKeys)
    {
        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return;
        }

        if (TryReadAndApplyMergeAlias(reader, dictionary, explicitKeys))
        {
            return;
        }

        YamlMergeKey.ReplayAlias(reader, typeof(Dictionary<string, object>));
        if (reader.TokenType == YamlTokenType.StartMapping || reader.TokenType == YamlTokenType.Alias)
        {
            var merged = Read(reader);
            if (merged is null)
            {
                return;
            }

            ApplyMergeDictionary(dictionary, merged, explicitKeys);
            return;
        }

        if (reader.TokenType == YamlTokenType.StartSequence)
        {
            reader.Read();
            while (reader.TokenType != YamlTokenType.EndSequence)
            {
                if (TryReadAndApplyMergeAlias(reader, dictionary, explicitKeys))
                {
                    continue;
                }

                YamlMergeKey.ReplayAlias(reader, typeof(Dictionary<string, object>));
                if (reader.TokenType != YamlTokenType.StartMapping && reader.TokenType != YamlTokenType.Alias)
                {
                    throw new YamlException(reader.SourceName, reader.Start, reader.End, "Merge sequence entries must be mappings.");
                }

                var merged = Read(reader);
                if (merged is not null)
                {
                    ApplyMergeDictionary(dictionary, merged, explicitKeys);
                }
            }

            reader.Read();
            return;
        }

        throw new YamlException(reader.SourceName, reader.Start, reader.End, "Merge key value must be a mapping or a sequence of mappings.");
    }

    /// <summary>Applies the mapping of an alias, which is read once for all the merge keys that refer to it when its values can be shared.</summary>
    /// <returns><see langword="false"/> when the reader is not on such an alias: it did not move.</returns>
    private bool TryReadAndApplyMergeAlias(YamlReader reader, Dictionary<string, object?> dictionary, HashSet<string>? explicitKeys)
    {
        if (reader.TokenType != YamlTokenType.Alias || reader.ReferenceReader is null || !YamlMergedValues.CanShare(reader, reader.GetConverter(typeof(object))))
            return false;

        if (!reader.TryReadMergedAlias<Dictionary<string, object?>>(out var merged))
        {
            var reading = reader.StartMergedAlias();
            YamlMergeKey.ReplayAlias(reader, typeof(Dictionary<string, object>));
            merged = Read(reader)!;
            if (YamlMergedValues.AreImmutable(merged))
            {
                reader.CompleteMergedAlias(reading, typeof(Dictionary<string, object>), merged, merged.Count);
            }
            else
            {
                reader.CancelMergedAlias(reading);
            }
        }

        ApplyMergeDictionary(dictionary, merged, explicitKeys);
        return true;
    }

    /// <remarks>
    /// A key an earlier mapping of the merge already provided keeps its value, so the merged key is recorded
    /// alongside the explicitly declared ones.
    /// </remarks>
    private static void ApplyMergeDictionary(Dictionary<string, object?> target, Dictionary<string, object?> merged, HashSet<string>? explicitKeys)
    {
        foreach (var pair in merged)
        {
            if (explicitKeys is not null && !explicitKeys.Add(pair.Key))
            {
                continue;
            }

            target[pair.Key] = pair.Value;
        }
    }

    private Dictionary<string, object?>? PopulateDictionary(YamlReader reader, Dictionary<string, object?> dictionary)
    {
        if (reader.TryReadAlias(out var rootAliasValue))
        {
            return (Dictionary<string, object?>)rootAliasValue!;
        }

        if (reader.TokenType == YamlTokenType.Alias)
        {
            throw new YamlException(reader.SourceName, reader.Start, reader.End, "Aliases are not supported when deserializing into a dictionary unless ReferenceHandling is Preserve.");
        }

        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return null;
        }

        if (reader.TokenType != YamlTokenType.StartMapping)
        {
            throw YamlThrowHelper.ThrowExpectedMapping(reader);
        }

        var options = reader.Options;
        var mergeEnabled = YamlMergeKey.IsEnabled(options);
        // The keys of the mapping, for its duplicates and its merge keys. The keys that a merge key must not replace only get
        // a set of their own when the mapping has a merge key.
        HashSet<string>? seenKeys = mergeEnabled || options.DuplicateKeyHandling != YamlDuplicateKeyHandling.LastWins ? reader.RentPropertyNameKeySet() : null;
        HashSet<string>? explicitKeys = null;
        if (reader.ReferenceReader is not null && reader.Anchor is not null)
        {
            reader.ReferenceReader.Register(reader.Anchor, dictionary);
        }

        reader.Read();
        while (reader.TokenType != YamlTokenType.EndMapping)
        {
            if (reader.TokenType != YamlTokenType.Scalar)
            {
                throw YamlThrowHelper.ThrowExpectedScalarKey(reader);
            }

            var isMergeKey = YamlMergeKey.IsMergeKey(reader);
            var key = reader.ScalarValue ?? string.Empty;
            reader.Read();

            if (isMergeKey)
            {
                explicitKeys ??= reader.CopyPropertyNameKeySet(seenKeys!);
                ReadAndApplyMerge(reader, dictionary, explicitKeys);
                continue;
            }

            explicitKeys?.Add(key);

            var wasSeen = seenKeys is not null && !seenKeys.Add(key);
            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.Error)
            {
                throw YamlThrowHelper.ThrowDuplicateMappingKey(reader, key);
            }

            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.FirstWins)
            {
                reader.Skip();
                continue;
            }

            var value = reader.GetConverter(typeof(object)).Read(reader, typeof(object));
            dictionary[key] = value;
        }

        reader.ReturnPropertyNameKeySet(seenKeys);
        reader.ReturnPropertyNameKeySet(explicitKeys);

        reader.Read();
        return dictionary;
    }
}
