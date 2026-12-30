#nullable enable // The file is embedded in the source generator, so we need to enable nullable reference types to avoid warnings in the generated code.
using Meziantou.Framework.Yaml.Schemas;

namespace Meziantou.Framework.Yaml.Serialization.Converters;

/// <summary>Recognizes the <c>&lt;&lt;</c> merge key of the YAML merge extension.</summary>
/// <remarks>The file is also embedded in the code generated for a <see cref="YamlSerializerContext"/>.</remarks>
[Microsoft.CodeAnalysis.Embedded]
internal static class YamlMergeKey
{
    /// <summary>The merge key text.</summary>
    public const string Key = "<<";

    /// <summary>Determines whether the schema in use resolves the merge key.</summary>
    public static bool IsEnabled(YamlSerializerOptions options)
        => options.Schema is YamlSchemaKind.Core or YamlSchemaKind.Extended;

    /// <summary>Determines whether the scalar the reader is positioned on is a merge key.</summary>
    /// <param name="reader">The reader positioned on a mapping key.</param>
    /// <remarks>
    /// The merge key is resolved from a plain <c>&lt;&lt;</c> scalar or from an explicit <c>!!merge</c> tag. A quoted or
    /// block scalar, and any other tag such as <c>!!str</c>, denote an ordinary key whose name happens to be
    /// <c>&lt;&lt;</c>. This must be checked before the reader advances past the key, because the style and the tag
    /// belong to the key token.
    /// </remarks>
    public static bool IsMergeKey(YamlReader reader)
    {
        return IsEnabled(reader.Options) && IsMergeKeyScalar(reader);
    }

    /// <summary>Determines whether the scalar the reader is positioned on is spelled as a merge key, whatever the schema in use.</summary>
    /// <param name="reader">The reader positioned on a mapping key.</param>
    /// <remarks>
    /// Generated code resolves whether the schema enables the merge key separately, so it only needs this part of
    /// <see cref="IsMergeKey"/>. The same rules about the style and the tag apply.
    /// </remarks>
    public static bool IsMergeKeyScalar(YamlReader reader)
    {
        if (reader.TokenType != YamlTokenType.Scalar || !string.Equals(reader.ScalarValue, Key, global::System.StringComparison.Ordinal))
        {
            return false;
        }

        return IsMergeKeyNode(reader.Tag, reader.ScalarStyle);
    }

    /// <summary>Determines whether a scalar whose value is <see cref="Key"/> is a merge key.</summary>
    internal static bool IsMergeKeyNode(string? tag, ScalarStyle style)
    {
        if (tag is not null)
        {
            return string.Equals(tag, ExtendedSchema.MergeShortTag, global::System.StringComparison.Ordinal) ||
                   string.Equals(tag, ExtendedSchema.MergeLongTag, global::System.StringComparison.Ordinal);
        }

        return style is ScalarStyle.Any or ScalarStyle.Plain;
    }

    /// <summary>Positions the reader on a copy of the mapping node a merge alias refers to.</summary>
    /// <param name="reader">The reader positioned on a merge value, or on an entry of a merge sequence.</param>
    /// <param name="targetType">The type the merge applies to, which is reported when aliases are not supported.</param>
    /// <remarks>
    /// A merge copies the entries of the anchored mapping node, as they appear in the document, so an alias is read
    /// like an inline mapping instead of taking the value the node was deserialized into. The reader does not move when
    /// it is not positioned on an alias.
    /// </remarks>
    public static void ReplayAlias(YamlReader reader, global::System.Type targetType)
    {
        if (reader.TokenType == YamlTokenType.Alias && !reader.TryReplayMappingAlias())
        {
            throw YamlThrowHelper.ThrowAliasNotSupported(reader, targetType);
        }
    }

    /// <summary>Positions the reader on a copy of the mapping node an alias refers to, for an object to read its entries.</summary>
    /// <param name="reader">The reader positioned on a merge value, or on an entry of a merge sequence.</param>
    /// <param name="targetType">The type the merge applies to, which is reported when aliases are not supported.</param>
    /// <param name="keyComparer">The comparer of the keys of the object.</param>
    /// <remarks>
    /// Like <see cref="ReplayAlias"/>, but the merge keys of the mapping can be replaced with the entries they provide, which
    /// <see cref="YamlMergedMappingKeys"/> handles.
    /// </remarks>
    public static void ReplayObjectAlias(YamlReader reader, global::System.Type targetType, global::System.Collections.Generic.IEqualityComparer<string> keyComparer)
    {
        if (reader.TokenType == YamlTokenType.Alias && !reader.TryReplayMergedMappingAlias(keyComparer))
        {
            throw YamlThrowHelper.ThrowAliasNotSupported(reader, targetType);
        }
    }

    /// <summary>Reads the alias of a merge key and adds the entries of its mapping to a dictionary, when they can be shared with the other aliases to it.</summary>
    /// <param name="reader">The reader positioned on a merge value, or on an entry of a merge sequence.</param>
    /// <param name="dictionary">The dictionary the entries are added to.</param>
    /// <param name="explicitKeys">
    /// The keys whose value the merge must not replace: the explicit keys of the mapping, and the keys an earlier mapping
    /// of the merge provided, which are added to the set.
    /// </param>
    /// <param name="state">The argument of <paramref name="read"/>.</param>
    /// <param name="read">The delegate that reads a dictionary, which must always be the same instance.</param>
    /// <returns><see langword="false"/> when the reader did not move.</returns>
    public static bool TryApplySharedMerge<TDictionary, TValue, TState>(
        YamlReader reader,
        global::System.Collections.Generic.IDictionary<string, TValue> dictionary,
        global::System.Collections.Generic.HashSet<string> explicitKeys,
        TState state,
        global::System.Func<YamlReader, TState, TDictionary?> read)
        where TDictionary : class, global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.KeyValuePair<string, TValue>>
    {
        if (!reader.TryReadMergedAlias<TDictionary, TValue, TState>(state, read, out var merged))
        {
            return false;
        }

        if (merged is global::System.Collections.Generic.Dictionary<string, TValue> mergedDictionary)
        {
            foreach (var pair in mergedDictionary)
            {
                if (explicitKeys.Add(pair.Key))
                {
                    dictionary[pair.Key] = pair.Value;
                }
            }
        }
        else if (merged is not null)
        {
            foreach (var pair in merged)
            {
                if (explicitKeys.Add(pair.Key))
                {
                    dictionary[pair.Key] = pair.Value;
                }
            }
        }

        return true;
    }

    /// <summary>Reads the value of a merge key and adds its entries to a dictionary whose keys are not strings.</summary>
    /// <param name="reader">The reader positioned on the value of the merge key.</param>
    /// <param name="dictionary">The dictionary the entries are added to.</param>
    /// <param name="explicitKeys">
    /// The keys whose value the merge must not replace: the explicit keys of the mapping, and the keys an earlier mapping
    /// of the merge provided, which are added to the set.
    /// </param>
    /// <param name="targetType">The type the merge applies to, which is reported when aliases are not supported.</param>
    /// <remarks>The value is null, a mapping, or a sequence of mappings, each read as a <see cref="global::System.Collections.Generic.Dictionary{TKey, TValue}"/>.</remarks>
    public static void ApplyMerge<TKey, TValue>(
        YamlReader reader,
        global::System.Collections.Generic.IDictionary<TKey, TValue> dictionary,
        global::System.Collections.Generic.HashSet<TKey> explicitKeys,
        global::System.Type targetType)
        where TKey : notnull
    {
        if (reader.TokenType == YamlTokenType.Scalar && YamlScalar.IsNull(reader))
        {
            reader.Read();
            return;
        }

        ReplayAlias(reader, targetType);
        if (reader.TokenType == YamlTokenType.StartMapping)
        {
            ApplyMergedMapping(reader, dictionary, explicitKeys);
            return;
        }

        if (reader.TokenType == YamlTokenType.StartSequence)
        {
            reader.Read();
            while (reader.TokenType != YamlTokenType.EndSequence)
            {
                ReplayAlias(reader, targetType);
                if (reader.TokenType != YamlTokenType.StartMapping)
                {
                    throw new YamlException(reader.SourceName, reader.Start, reader.End, "Merge sequence entries must be mappings.");
                }

                ApplyMergedMapping(reader, dictionary, explicitKeys);
            }

            reader.Read();
            return;
        }

        throw new YamlException(reader.SourceName, reader.Start, reader.End, "Merge key value must be a mapping or a sequence of mappings.");
    }

    private static void ApplyMergedMapping<TKey, TValue>(
        YamlReader reader,
        global::System.Collections.Generic.IDictionary<TKey, TValue> dictionary,
        global::System.Collections.Generic.HashSet<TKey> explicitKeys)
        where TKey : notnull
    {
        var mergedType = typeof(global::System.Collections.Generic.Dictionary<TKey, TValue>);
        if (reader.GetConverter(mergedType).Read(reader, mergedType) is global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.KeyValuePair<TKey, TValue>> merged)
        {
            foreach (var pair in merged)
            {
                if (explicitKeys.Add(pair.Key))
                {
                    dictionary[pair.Key] = pair.Value;
                }
            }
        }
    }
}
