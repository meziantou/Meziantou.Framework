using System.Diagnostics;
using System.Reflection;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

internal static class YamlDictionaryConverterHelper
{
    internal static bool TryWriteReference(YamlWriter writer, object referenceValue)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(referenceValue);

        // The runtime type decides whether the value is tracked: a boxed value type is not an identity worth preserving.
        return writer.TryWriteReference(referenceValue);
    }

    internal static void WriteEntries<TValue>(YamlWriter writer, IEnumerable<KeyValuePair<string, TValue>> entries, YamlConverter valueConverter)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(valueConverter);

        writer.WriteStartMapping();

        // A dictionary is enumerated without boxing its enumerator, and the values are written by the typed converter
        var typedValueConverter = valueConverter as YamlConverter<TValue>;
        if (entries is Dictionary<string, TValue> dictionary)
        {
            foreach (var pair in dictionary)
            {
                writer.WriteDictionaryPropertyName(pair.Key);
                SequenceReadHelpers.WriteElement(writer, typedValueConverter, valueConverter, pair.Value);
            }
        }
        else
        {
            foreach (var pair in entries)
            {
                writer.WriteDictionaryPropertyName(pair.Key);
                SequenceReadHelpers.WriteElement(writer, typedValueConverter, valueConverter, pair.Value);
            }
        }

        writer.WriteEndMapping();
    }

    internal static void WriteEntries<TKey, TValue>(YamlWriter writer, IEnumerable<KeyValuePair<TKey, TValue>> entries, YamlConverter valueConverter)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(valueConverter);
        EnsureSupportedKeyType(writer, typeof(TKey));

        writer.WriteStartMapping();
        var typedValueConverter = valueConverter as YamlConverter<TValue>;
        foreach (var pair in entries)
        {
            WriteKey(writer, pair.Key);
            SequenceReadHelpers.WriteElement(writer, typedValueConverter, valueConverter, pair.Value);
        }

        writer.WriteEndMapping();
    }

    /// <summary>Throws when the keys of <paramref name="keyType"/> cannot be written as scalars and read back.</summary>
    /// <remarks>
    /// A key is written with its invariant text representation and read by the converter of its type, which only
    /// round-trips for the scalar types the serializer knows, for <see cref="object"/>, and for a type handled by a
    /// custom converter. Any other key, such as an object, used to be written as the text returned by
    /// <see cref="object.ToString"/> and could not be read back. The source generator reports the same key types.
    /// </remarks>
    internal static void EnsureSupportedKeyType(YamlReaderWriterBase readerOrWriter, Type keyType)
    {
        if (IsSupportedKeyType(keyType) ||
            keyType.GetCustomAttribute<YamlConverterAttribute>(inherit: false) is not null ||
            readerOrWriter.TryGetCustomConverter(keyType, out _))
        {
            return;
        }

        throw new NotSupportedException($"Dictionary key type '{keyType}' is not supported. Use a string, an enum, a scalar type such as int or Guid, or object.");
    }

    internal static bool IsSupportedKeyType(Type keyType)
    {
        keyType = Nullable.GetUnderlyingType(keyType) ?? keyType;
        return keyType.IsPrimitive ||
               keyType.IsEnum ||
               keyType == typeof(string) ||
               keyType == typeof(object) ||
               keyType == typeof(decimal) ||
               keyType == typeof(DateTime) ||
               keyType == typeof(DateTimeOffset) ||
               keyType == typeof(DateOnly) ||
               keyType == typeof(TimeOnly) ||
               keyType == typeof(TimeSpan) ||
               keyType == typeof(Guid) ||
               keyType == typeof(Uri) ||
               keyType == typeof(CultureInfo) ||
               keyType == typeof(Half) ||
               keyType == typeof(Int128) ||
               keyType == typeof(UInt128) ||
               keyType == typeof(System.Numerics.BigInteger) ||
               keyType == typeof(System.Version) ||
               keyType == typeof(System.Text.Rune)
#if NET11_0_OR_GREATER
               || keyType == typeof(BFloat16)
               || keyType == typeof(Decimal32)
               || keyType == typeof(Decimal64)
               || keyType == typeof(Decimal128)
#endif
               ;
    }

    internal static void WriteKey<TKey>(YamlWriter writer, TKey key)
    {
        if (key is null)
        {
            throw new YamlException(Mark.Empty, Mark.Empty, "Dictionary key cannot be null.");
        }

        // A key of a type the serializer does not know is read by the custom converter of its type (see ReadDictionary),
        // so it is written by that converter too: its text representation is not, in general, what the converter reads.
        if (!IsSupportedKeyType(typeof(TKey)))
        {
            WriteKeyWithConverter(writer, writer.GetConverter(typeof(TKey)), typeof(TKey), key);
            return;
        }

        if (key is string textKey)
        {
            var name = writer.ConvertDictionaryKey(textKey);
            if (typeof(TKey) == typeof(string))
            {
                if (writer.Options.DictionaryKeyPolicy is not null)
                {
                    writer.AddDictionaryKey(name, name, textKey);
                }

                writer.WritePropertyName(name);
                return;
            }

            // The key of a dictionary of any other key type is read by the converter of that type: a plain "1" key
            // of a Dictionary<object, TValue> would be read back as a number.
            if (writer.ShouldQuoteAmbiguousScalar(name))
            {
                AddObjectKey<TKey>(writer, name, isString: true);
                writer.WritePropertyName(name, ScalarStyle.DoubleQuoted);
                return;
            }

            AddObjectKey<TKey>(writer, name, isString: !writer.Options.ScalarStylePreferences.PreferPlainStyle);
            writer.WritePropertyName(name);
            return;
        }

        // An enum key is read through the built-in enum converter, which accepts the YamlEnumMemberName names, so it is
        // written with the same names as an enum value, even when a custom converter handles the values of the enum.
        if (key is Enum &&
            (writer.GetConverter(key.GetType()) as IYamlEnumNameFormatter ?? YamlReaderWriterBase.YamlBuiltInConverters.CreateConverter(key.GetType()) as IYamlEnumNameFormatter) is { } enumNameFormatter)
        {
            var enumName = enumNameFormatter.FormatName(key);
            AddObjectKey<TKey>(writer, enumName, isString: !writer.Options.ScalarStylePreferences.PreferPlainStyle);
            writer.WritePropertyName(enumName);
            return;
        }

        // ScalarStylePreferences.PreferPlainStyle = false quotes the keys, which would read a number or a boolean key
        // back as a string
        var text = FormatNonStringKey(key);

        // The JSON schema has no spelling for the non-finite floats, which are tagged as they are when written as values
        if (key is double or float or Half && text is ".inf" or "-.inf" or ".nan" && writer.Options.Schema is YamlSchemaKind.Json)
        {
            AddObjectKey<TKey>(writer, text, isString: false, isFloat: true);
            writer.WriteTag("!!float");
        }
        else
        {
            AddObjectKey<TKey>(writer, text, isString: false);
        }

        writer.WritePropertyName(text, writer.ReadsAsBooleanOrNumber(text) ? ScalarStyle.Plain : ScalarStyle.Any);
    }

    // The keys of a dictionary of objects can have several types, whose values are written alike: they are compared with
    // the values they are read back as. The keys of one type are written differently when they differ.
    private static void AddObjectKey<TKey>(YamlWriter writer, string text, bool isString, bool isFloat = false)
    {
        if (typeof(TKey) != typeof(object))
            return;

        object key = text;
        if (isFloat && YamlScalar.TryParseDouble(text, out var number))
        {
            key = number;
        }
        else if (!isString)
        {
            key = YamlScalar.ResolvePlainKey(text, writer.Options);
        }

        writer.AddDictionaryKey(key, text);
    }

    /// <summary>Writes a key with the converter of its type.</summary>
    /// <remarks>
    /// A converter writes a value, which the writer does not accept where a key is expected. The converter writes the key
    /// in a document of its own instead, and the scalar it contains, with its style and tag, is written as the key, so
    /// that it is read back the same way.
    /// </remarks>
    private static void WriteKeyWithConverter(YamlWriter writer, YamlConverter converter, Type keyType, object key)
    {
        var keyDocument = new StringBuilder();
        converter.Write(new YamlWriter(keyDocument, writer.Options), key);

        var reader = YamlReader.CreateForWrittenText(keyDocument.ToString(), writer.Options);
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case YamlTokenType.Scalar:
                    if (reader.Tag is { } tag)
                    {
                        writer.WriteResolvedTag(tag);
                    }

                    var name = reader.ScalarValue ?? string.Empty;
                    writer.AddDictionaryKey((reader.Tag, name, reader.ScalarStyle is ScalarStyle.Any or ScalarStyle.Plain), name);
                    writer.WritePropertyName(name, reader.ScalarStyle);
                    return;

                case YamlTokenType.StartMapping or YamlTokenType.StartSequence or YamlTokenType.Alias:
                    throw new YamlException(Mark.Empty, Mark.Empty, $"The converter of the dictionary key type '{keyType}' must write a scalar.");
            }
        }

        throw new YamlException(Mark.Empty, Mark.Empty, $"The converter of the dictionary key type '{keyType}' did not write a value.");
    }

    internal static string FormatNonStringKey<T>(T key)
    {
        if (key is bool boolValue)
        {
            return boolValue ? "true" : "false";
        }

        switch (key)
        {
            case double doubleValue:
                return YamlScalar.FormatFloatingPoint(doubleValue);
            case float floatValue:
                return YamlScalar.FormatFloatingPoint(floatValue);
            case Half halfValue:
                return YamlScalar.FormatFloatingPoint(halfValue);
        }

        if (key is DateTime dateTime)
        {
            return dateTime.ToString("O", CultureInfo.InvariantCulture);
        }

        if (key is DateTimeOffset dateTimeOffset)
        {
            return dateTimeOffset.ToString("O", CultureInfo.InvariantCulture);
        }

        if (key is Guid guid)
        {
            return guid.ToString("D");
        }

        if (key is TimeSpan timeSpan)
        {
            return timeSpan.ToString("c", CultureInfo.InvariantCulture);
        }

        if (key is DateOnly dateOnly)
        {
            return dateOnly.ToString("O", CultureInfo.InvariantCulture);
        }

        if (key is TimeOnly timeOnly)
        {
            return timeOnly.ToString("O", CultureInfo.InvariantCulture);
        }

        if (key is Uri uri)
        {
            return uri.OriginalString;
        }

        if (key is CultureInfo culture)
        {
            return culture.Name;
        }

        if (key is IFormattable formattable)
        {
            return formattable.ToString(format: null, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return key is null ? string.Empty : key.ToString() ?? string.Empty;
    }

    internal static TDictionary? ReadStringDictionary<TDictionary, TValue>(
        YamlReader reader,
        ref YamlConverter? valueConverter,
        Func<YamlSerializerOptions, TDictionary> createDictionary,
        string containerKind,
        TDictionary? dictionary = null)
        where TDictionary : class, IDictionary<string, TValue>
    {
        if (reader.TryReadAlias(out var rootAliasValue))
        {
            return (TDictionary)rootAliasValue!;
        }

        if (reader.TokenType == YamlTokenType.Alias)
        {
            throw new YamlException(reader.SourceName, reader.Start, reader.End, $"Aliases are not supported when deserializing into a {containerKind} unless ReferenceHandling is Preserve.");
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

        valueConverter ??= reader.GetConverter(typeof(TValue));
        var typedValueConverter = valueConverter as YamlConverter<TValue>;

        var options = reader.Options;
        dictionary ??= createDictionary(options);
        var mergeEnabled = YamlMergeKey.IsEnabled(options);
        var checksDuplicates = options.DuplicateKeyHandling != YamlDuplicateKeyHandling.LastWins;

        // The keys of the mapping, for its duplicates and its merge keys. Until a merge key adds other keys, the keys of a
        // dictionary that starts empty and compares them as the set does are the keys of the mapping, so they are not
        // hashed into a set too. The keys that a merge key must not replace only get a set of their own when the mapping
        // has a merge key.
        var keysAreDictionaryKeys = dictionary.Count == 0 && ComparesKeysWith<TDictionary, TValue>(dictionary, reader.PropertyNameComparer);
        HashSet<string>? seenKeys = !keysAreDictionaryKeys && (mergeEnabled || checksDuplicates) ? reader.RentPropertyNameKeySet() : null;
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
                if (keysAreDictionaryKeys)
                {
                    seenKeys = reader.RentPropertyNameKeySet();
                    seenKeys.UnionWith(dictionary.Keys);
                    keysAreDictionaryKeys = false;
                }

                explicitKeys ??= reader.CopyPropertyNameKeySet(seenKeys!);
                ReadAndApplyMerge<TDictionary, TValue>(reader, ref valueConverter, dictionary, explicitKeys, createDictionary, containerKind);
                continue;
            }

            explicitKeys?.Add(key);

            var wasSeen = keysAreDictionaryKeys
                ? checksDuplicates && dictionary.ContainsKey(key)
                : seenKeys is not null && !seenKeys.Add(key);
            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.Error)
            {
                throw YamlThrowHelper.ThrowDuplicateMappingKey(reader, key);
            }

            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.FirstWins)
            {
                reader.Skip();
                continue;
            }

            Debug.Assert(valueConverter is not null);
            dictionary[key] = SequenceReadHelpers.ReadElement(reader, typedValueConverter, valueConverter);
        }

        reader.ReturnPropertyNameKeySet(seenKeys);
        reader.ReturnPropertyNameKeySet(explicitKeys);

        reader.Read();
        return dictionary;
    }

    // Only the dictionaries of the BCL are known to find a key with the comparer they report
    private static bool ComparesKeysWith<TDictionary, TValue>(TDictionary dictionary, StringComparer comparer)
        where TDictionary : class, IDictionary<string, TValue>
    {
        if (dictionary.GetType() == typeof(Dictionary<string, TValue>))
            return Equals(((Dictionary<string, TValue>)(object)dictionary).Comparer, comparer);

        if (dictionary.GetType() == typeof(OrderedDictionary<string, TValue>))
            return Equals(((OrderedDictionary<string, TValue>)(object)dictionary).Comparer, comparer);

        return false;
    }

    internal static TDictionary? ReadDictionary<TDictionary, TKey, TValue>(
        YamlReader reader,
        ref YamlConverter? keyConverter,
        ref YamlConverter? valueConverter,
        Func<TDictionary> createDictionary,
        string containerKind,
        TDictionary? dictionary = null)
        where TDictionary : class, IDictionary<TKey, TValue>
        where TKey : notnull
    {
        if (reader.TryReadAlias(out var rootAliasValue))
        {
            return (TDictionary)rootAliasValue!;
        }

        if (reader.TokenType == YamlTokenType.Alias)
        {
            throw new YamlException(reader.SourceName, reader.Start, reader.End, $"Aliases are not supported when deserializing into a {containerKind} unless ReferenceHandling is Preserve.");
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

        if (keyConverter is null)
        {
            EnsureSupportedKeyType(reader, typeof(TKey));

            // A key of a scalar type is read by the built-in converter of its type, the way it is written: a custom
            // converter of the key type only applies to values. A key of any other type is read by its custom converter.
            var keyType = Nullable.GetUnderlyingType(typeof(TKey)) ?? typeof(TKey);
            keyConverter = IsSupportedKeyType(keyType)
                ? YamlReaderWriterBase.YamlBuiltInConverters.CreateConverter(keyType) ?? reader.GetConverter(typeof(TKey))
                : reader.GetConverter(typeof(TKey));
        }

        valueConverter ??= reader.GetConverter(typeof(TValue));

        dictionary ??= createDictionary();
        var options = reader.Options;
        var mergeEnabled = YamlMergeKey.IsEnabled(options);
        var checksDuplicates = options.DuplicateKeyHandling != YamlDuplicateKeyHandling.LastWins;

        // The keys of the mapping, for its duplicates and its merge keys. Until a merge key adds other keys, the keys of a
        // dictionary that starts empty are the keys of the mapping, so they are not hashed into a set too. The entries a
        // populated dictionary already has are not keys of the mapping, so its keys get a set of their own.
        var keysAreDictionaryKeys = dictionary.Count == 0;
        HashSet<TKey>? seenKeys = !keysAreDictionaryKeys && (mergeEnabled || checksDuplicates) ? new HashSet<TKey>(GetKeyComparer<TDictionary, TKey, TValue>(dictionary)) : null;
        HashSet<TKey>? explicitKeys = null;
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

            if (YamlMergeKey.IsMergeKey(reader))
            {
                reader.Read();
                if (keysAreDictionaryKeys)
                {
                    seenKeys = new HashSet<TKey>(dictionary.Keys, GetKeyComparer<TDictionary, TKey, TValue>(dictionary));
                    keysAreDictionaryKeys = false;
                }

                Debug.Assert(seenKeys is not null);
                explicitKeys ??= new HashSet<TKey>(seenKeys, seenKeys.Comparer);
                ReadAndApplyMerge<TDictionary, TKey, TValue>(reader, ref keyConverter, ref valueConverter, dictionary, explicitKeys, createDictionary, containerKind);
                continue;
            }

            Debug.Assert(keyConverter is not null && valueConverter is not null);
            var keyLocation = reader.CurrentLocation;
            object? rawKey;
            try
            {
                rawKey = keyConverter.Read(reader, typeof(TKey));
            }
            catch (YamlException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new YamlException(reader.SourceName, keyLocation.Start, keyLocation.End, exception.Message, exception);
            }

            if (rawKey is null)
            {
                throw new YamlException(reader.SourceName, keyLocation.Start, keyLocation.End, "Dictionary key cannot be null.");
            }

            var key = (TKey)rawKey;
            explicitKeys?.Add(key);

            // A duplicate is found before its value is read, so a value that is discarded is not deserialized
            var wasSeen = keysAreDictionaryKeys
                ? checksDuplicates && dictionary.ContainsKey(key)
                : seenKeys is not null && !seenKeys.Add(key);
            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.Error)
            {
                throw YamlThrowHelper.ThrowDuplicateMappingKey(reader, key.ToString() ?? string.Empty);
            }

            if (wasSeen && options.DuplicateKeyHandling == YamlDuplicateKeyHandling.FirstWins)
            {
                reader.Skip();
                continue;
            }

            object? rawValue;
            try
            {
                rawValue = valueConverter.Read(reader, typeof(TValue));
            }
            catch (YamlException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new YamlException(reader.SourceName, keyLocation.Start, keyLocation.End, exception.Message, exception);
            }

            dictionary[key] = (TValue)rawValue!;
        }

        reader.Read();
        return dictionary;
    }

    // The keys of the dictionaries of the BCL are compared with the comparer they report, the others with the default one
    private static IEqualityComparer<TKey> GetKeyComparer<TDictionary, TKey, TValue>(TDictionary dictionary)
        where TDictionary : class, IDictionary<TKey, TValue>
        where TKey : notnull
    {
        return dictionary switch
        {
            Dictionary<TKey, TValue> value => value.Comparer,
            OrderedDictionary<TKey, TValue> value => value.Comparer,
            _ => EqualityComparer<TKey>.Default,
        };
    }

    private static void ReadAndApplyMerge<TDictionary, TKey, TValue>(
        YamlReader reader,
        ref YamlConverter? keyConverter,
        ref YamlConverter? valueConverter,
        TDictionary dictionary,
        HashSet<TKey> explicitKeys,
        Func<TDictionary> createDictionary,
        string containerKind)
        where TDictionary : class, IDictionary<TKey, TValue>
        where TKey : notnull
    {
        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return;
        }

        YamlMergeKey.ReplayAlias(reader, typeof(TDictionary));
        if (reader.TokenType == YamlTokenType.StartMapping || reader.TokenType == YamlTokenType.Alias)
        {
            var merged = ReadDictionary<TDictionary, TKey, TValue>(reader, ref keyConverter, ref valueConverter, createDictionary, containerKind);
            if (merged is not null)
            {
                ApplyMergeDictionary(dictionary, merged, explicitKeys);
            }

            return;
        }

        if (reader.TokenType == YamlTokenType.StartSequence)
        {
            reader.Read();
            while (reader.TokenType != YamlTokenType.EndSequence)
            {
                YamlMergeKey.ReplayAlias(reader, typeof(TDictionary));
                if (reader.TokenType != YamlTokenType.StartMapping && reader.TokenType != YamlTokenType.Alias)
                {
                    throw new YamlException(reader.SourceName, reader.Start, reader.End, "Merge sequence entries must be mappings.");
                }

                var merged = ReadDictionary<TDictionary, TKey, TValue>(reader, ref keyConverter, ref valueConverter, createDictionary, containerKind);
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

    /// <remarks>
    /// A key an earlier mapping of the merge already provided keeps its value, so the merged key is recorded
    /// alongside the explicitly declared ones.
    /// </remarks>
    private static void ApplyMergeDictionary<TKey, TValue>(
        IDictionary<TKey, TValue> target,
        IEnumerable<KeyValuePair<TKey, TValue>> merged,
        HashSet<TKey> explicitKeys)
    {
        foreach (var pair in merged)
        {
            if (explicitKeys.Add(pair.Key))
            {
                target[pair.Key] = pair.Value;
            }
        }
    }

    private static void ReadAndApplyMerge<TDictionary, TValue>(
        YamlReader reader,
        ref YamlConverter? valueConverter,
        TDictionary dictionary,
        HashSet<string>? explicitKeys,
        Func<YamlSerializerOptions, TDictionary> createDictionary,
        string containerKind)
        where TDictionary : class, IDictionary<string, TValue>
    {
        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return;
        }

        if (TryReadAndApplyMergeAlias<TDictionary, TValue>(reader, ref valueConverter, dictionary, explicitKeys, createDictionary, containerKind))
        {
            return;
        }

        YamlMergeKey.ReplayAlias(reader, typeof(TDictionary));
        if (reader.TokenType == YamlTokenType.StartMapping || reader.TokenType == YamlTokenType.Alias)
        {
            var merged = ReadStringDictionary<TDictionary, TValue>(reader, ref valueConverter, createDictionary, containerKind);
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
                if (TryReadAndApplyMergeAlias<TDictionary, TValue>(reader, ref valueConverter, dictionary, explicitKeys, createDictionary, containerKind))
                {
                    continue;
                }

                YamlMergeKey.ReplayAlias(reader, typeof(TDictionary));
                if (reader.TokenType != YamlTokenType.StartMapping && reader.TokenType != YamlTokenType.Alias)
                {
                    throw new YamlException(reader.SourceName, reader.Start, reader.End, "Merge sequence entries must be mappings.");
                }

                var merged = ReadStringDictionary<TDictionary, TValue>(reader, ref valueConverter, createDictionary, containerKind);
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
    private static bool TryReadAndApplyMergeAlias<TDictionary, TValue>(
        YamlReader reader,
        ref YamlConverter? valueConverter,
        TDictionary dictionary,
        HashSet<string>? explicitKeys,
        Func<YamlSerializerOptions, TDictionary> createDictionary,
        string containerKind)
        where TDictionary : class, IDictionary<string, TValue>
    {
        // The values of another type can be objects that the dictionaries must not share, or depend on the state of a converter
        if (reader.TokenType != YamlTokenType.Alias || reader.ReferenceReader is null || !YamlMergedValues.CanShare(reader, valueConverter))
            return false;

        if (!reader.TryReadMergedAlias<TDictionary>(out var merged))
        {
            var reading = reader.StartMergedAlias();
            YamlMergeKey.ReplayAlias(reader, typeof(TDictionary));
            merged = ReadStringDictionary<TDictionary, TValue>(reader, ref valueConverter, createDictionary, containerKind)!;
            if (ComparesKeysWith<TDictionary, TValue>(merged, reader.PropertyNameComparer) && YamlMergedValues.AreImmutable(merged))
            {
                reader.CompleteMergedAlias(reading, typeof(TDictionary), merged, merged.Count);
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
    private static void ApplyMergeDictionary<TValue>(
        IDictionary<string, TValue> target,
        IEnumerable<KeyValuePair<string, TValue>> merged,
        HashSet<string>? explicitKeys)
    {
        // The dictionaries of the BCL are copied without the calls of the interfaces for each entry
        if (merged is Dictionary<string, TValue> mergedDictionary && target.GetType() == typeof(Dictionary<string, TValue>))
        {
            var targetDictionary = (Dictionary<string, TValue>)target;
            if (targetDictionary.Count == 0)
            {
                targetDictionary.EnsureCapacity(mergedDictionary.Count + 1);
            }

            foreach (var pair in mergedDictionary)
            {
                if (explicitKeys is null || explicitKeys.Add(pair.Key))
                {
                    targetDictionary[pair.Key] = pair.Value;
                }
            }

            return;
        }

        foreach (var pair in merged)
        {
            if (explicitKeys is not null && !explicitKeys.Add(pair.Key))
            {
                continue;
            }

            target[pair.Key] = pair.Value;
        }
    }
}
