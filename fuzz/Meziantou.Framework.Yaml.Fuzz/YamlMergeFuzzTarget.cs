using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>
/// An object has the values that a dictionary reads from the same mapping, whatever the merge keys, their nesting, their
/// aliases and the duplicate keys, with a parameterless constructor or not, with the reflection-based serializer or the
/// source-generated one. A dictionary reads the merged mappings as dictionaries before it copies their entries, and an
/// object reads their entries directly into its members. A populated member has the items of its initial value, then the ones
/// of the only key that provides its value. A dictionary of the BCL shares the merged mappings that several aliases refer to:
/// it has the same entries, in the same order, and the same errors as a type of dictionary that does not. An object reads the
/// mappings that merge other ones as mappings without merge keys, which count towards the same limits.
/// </summary>
internal static class YamlMergeFuzzTarget
{
    public static readonly string[] Tokens =
    [
        "<<", "<<: ", "{", "}", "[", "]", ", ", ": ", "\n", "  ", "a", "b", "c", "x", "base", "1", "2", "3", "~", "&a ", "&b ", "*a", "*b", "<<: *a", "<<: *b", "<<: [*a, *b]", "<<: {<<: *a", "!!merge ", "\"<<\"",
    ];

    [FuzzTarget("yaml-merge")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    public static void Run(byte optionsIndex, string yaml)
    {
        // The limit is reached by the replayed nodes, which do not depend on the type that is read
        var options = new YamlSerializerOptions
        {
            ReferenceHandling = YamlReferenceHandling.Preserve,
            DuplicateKeyHandling = (YamlDuplicateKeyHandling)(optionsIndex % 3),
            MaxAliasExpansionNodeCount = 10_000,
        };
        var context = new MergeFuzzContext(options);

        // The dictionaries of this type always read the merged mappings again
        var expected = ReadObjects<UnsharedIntDictionary>(useContext: false)?.ToDictionary(mapping => mapping.Key, mapping => (Dictionary<string, int>?)mapping.Value, StringComparer.Ordinal);
        Compare(expected, Read(useContext: false), "the dictionary", (left, right) => left.SequenceEqual(right));
        Compare(expected, Read(useContext: true), "the generated dictionary", (left, right) => left.Count == right.Count && left.All(entry => right.TryGetValue(entry.Key, out var value) && value == entry.Value));
        foreach (var (name, useContext) in (ReadOnlySpan<(string, bool)>)[("reflection", false), ("generated code", true)])
        {
            Compare(expected, ReadObjects<MergeTarget>(useContext), "the object read by " + name, (left, right) => Get(left, "a") == right.A && Get(left, "b") == right.B && Get(left, "c") == right.C);
            Compare(expected, ReadObjects<MergeRecord>(useContext), "the record read by " + name, (left, right) => Get(left, "a") == right.A && Get(left, "b") == right.B && Get(left, "c") == right.C);

            // The extension data is read as untyped values, which a tag can make invalid: "!!bool 1" is an integer, but not a Boolean
            if (!yaml.Replace("!!merge", string.Empty, StringComparison.Ordinal).Contains('!', StringComparison.Ordinal))
            {
                Compare(expected, ReadObjects<MergeExtensible>(useContext), "the extensible object read by " + name, (left, right) => Get(left, "a") == right.A && left.Keys.Where(key => key != "a").ToHashSet(StringComparer.Ordinal).SetEquals(right.Extra?.Keys ?? Enumerable.Empty<string>()));
            }
        }

        // An alias gives a populated member the anchored value instead of adding its items
        if (!yaml.Contains('*', StringComparison.Ordinal))
        {
            var expectedLists = ReadObjects<Dictionary<string, List<int>?>>(useContext: false);
            foreach (var (name, useContext) in (ReadOnlySpan<(string, bool)>)[("reflection", false), ("generated code", true)])
            {
                Compare(expectedLists, ReadObjects<MergePopulated>(useContext), "the populated object read by " + name, (left, right) => IsPopulated(left, "a", right.A) && IsPopulated(left, "b", right.B));
                Compare(expectedLists, ReadObjects<MergePopulatedRecord>(useContext), "the populated record read by " + name, (left, right) => IsPopulated(left, "a", right.A) && IsPopulated(left, "b", right.B) && HasItems(left, "c", right.C));
            }
        }

        // The limits are low enough to be reached by the aliases
        var sharedOptions = new YamlSerializerOptions
        {
            ReferenceHandling = YamlReferenceHandling.Preserve,
            DuplicateKeyHandling = options.DuplicateKeyHandling,
            MaxAliasExpansionNodeCount = optionsIndex < 64 ? 10_000 : optionsIndex / 4,
            MaxDepth = optionsIndex < 128 ? 64 : 2 + (optionsIndex % 7),
        };
        var sharedContext = new MergeFuzzContext(sharedOptions);
        CompareShared<UnsharedDictionary, Dictionary<string, string?>, string?>();
        CompareShared<UnsharedUntypedDictionary, Dictionary<string, object?>, object?>();
        var integers = CompareShared<UnsharedIntDictionary, Dictionary<string, int>, int>();

        // The errors of the limits contain this word, which can also be a key or a value of the document
        if (integers.Contains("maximum", StringComparison.Ordinal) && !yaml.Contains("maximum", StringComparison.Ordinal))
        {
            foreach (var useContext in (ReadOnlySpan<bool>)[false, true])
            {
                FuzzAssert.True(ReadShared<MergeTarget>(useContext) is null, "The object does not reach a limit that the dictionary reaches");
                FuzzAssert.True(ReadShared<MergeRecord>(useContext) is null, "The record does not reach a limit that the dictionary reaches");
            }
        }
        else if (Capture(() => YamlSerializer.Deserialize<Dictionary<string, UnsharedIntDictionary?>>(yaml, sharedOptions)) is { } unshared)
        {
            var values = unshared.ToDictionary(mapping => mapping.Key, mapping => (Dictionary<string, int>?)mapping.Value, StringComparer.Ordinal);
            foreach (var useContext in (ReadOnlySpan<bool>)[false, true])
            {
                Compare(values, ReadShared<MergeTarget>(useContext), "the object read with low limits", (left, right) => Get(left, "a") == right.A && Get(left, "b") == right.B && Get(left, "c") == right.C);
                Compare(values, ReadShared<MergeRecord>(useContext), "the record read with low limits", (left, right) => Get(left, "a") == right.A && Get(left, "b") == right.B && Get(left, "c") == right.C);
            }
        }

        string CompareShared<TUnshared, TShared, TValue>()
            where TUnshared : Dictionary<string, TValue>
            where TShared : Dictionary<string, TValue>
        {
            var unshared = Describe<TUnshared, TValue>(() => YamlSerializer.Deserialize<Dictionary<string, TUnshared?>>(yaml, sharedOptions));
            FuzzAssert.Equal(unshared, Describe<TShared, TValue>(() => YamlSerializer.Deserialize<Dictionary<string, TShared?>>(yaml, sharedOptions)), "The dictionaries that share their merged mappings are different");
            FuzzAssert.Equal(
                Describe<TUnshared, TValue>(() => YamlSerializer.Deserialize<Dictionary<string, TUnshared?>>(yaml, sharedContext)),
                Describe<TShared, TValue>(() => YamlSerializer.Deserialize<Dictionary<string, TShared?>>(yaml, sharedContext)),
                "The generated dictionaries that share their merged mappings are different");
            return unshared;
        }

        Dictionary<string, T?>? ReadShared<T>(bool useContext)
            where T : class
            => Capture(() => useContext ? YamlSerializer.Deserialize<Dictionary<string, T?>>(yaml, sharedContext) : YamlSerializer.Deserialize<Dictionary<string, T?>>(yaml, sharedOptions));

        Dictionary<string, Dictionary<string, int>?>? Read(bool useContext) => ReadObjects<Dictionary<string, int>>(useContext);

        Dictionary<string, T?>? ReadObjects<T>(bool useContext)
            where T : class
            => Capture(() => useContext ? YamlSerializer.Deserialize<Dictionary<string, T?>>(yaml, context) : YamlSerializer.Deserialize<Dictionary<string, T?>>(yaml, options));
    }

    private static string Describe<T, TValue>(Func<Dictionary<string, T?>?> read)
        where T : Dictionary<string, TValue>
    {
        try
        {
            return string.Join('\n', (read() ?? []).Select(mapping => mapping.Key + ": " + (mapping.Value is null ? "~" : DescribeEntries(mapping.Value, depth: 0))));
        }
        catch (YamlException exception)
        {
            // The runtime writes the full name of a type, or only its name, in the errors of the invalid casts
            var message = exception.Message.Replace(typeof(T).ToString(), "dictionary", StringComparison.Ordinal);
            return typeof(T).IsGenericType ? message : message.Replace(typeof(T).Name, "dictionary", StringComparison.Ordinal);
        }
    }

    private static string DescribeEntries<TKey, TValue>(IEnumerable<KeyValuePair<TKey, TValue>> entries, int depth)
        => string.Join(", ", entries.Select(entry => "'" + entry.Key + "' = " + DescribeValue(entry.Value, depth)));

    // An untyped value can contain itself
    private static string DescribeValue(object? value, int depth) => value switch
    {
        null => "~",
        _ when depth > 4 => "...",
        Dictionary<object, object?> mapping => "{" + DescribeEntries(mapping, depth + 1) + "}",

        // An alias gives the instance of the anchored mapping, whose type is the one of the dictionary that is read
        Dictionary<string, object?> mapping => "{" + DescribeEntries(mapping, depth + 1) + "}",
        List<object?> sequence => "[" + string.Join(", ", sequence.Select(item => DescribeValue(item, depth + 1))) + "]",
        _ => value.GetType().Name + " '" + Convert.ToString(value, CultureInfo.InvariantCulture) + "'",
    };

    // A dictionary also reads the values that an explicit key replaces, so an object can accept a document that the
    // dictionary rejects, but not the opposite
    private static void Compare<TValue, T>(Dictionary<string, Dictionary<string, TValue>?>? expected, Dictionary<string, T?>? actual, string name, Func<Dictionary<string, TValue>, T, bool> equals)
        where T : class
    {
        if (expected is null)
            return;

        FuzzAssert.True(actual is not null, $"The dictionary is read, but not {name}");
        FuzzAssert.Equal(expected.Count, actual.Count, $"The dictionary and {name} have different numbers of mappings");
        foreach (var (key, value) in expected)
        {
            FuzzAssert.True(actual.TryGetValue(key, out var other), $"A mapping of the dictionary is missing: {name}");
            FuzzAssert.True(value is null ? other is null : other is not null && equals(value, other), $"The dictionary and {name} have different values for '{key}'");
        }
    }

    private static int? Get(Dictionary<string, int> values, string key) => values.TryGetValue(key, out var value) ? value : null;

    private static bool IsPopulated(Dictionary<string, List<int>?> values, string key, List<int>? actual)
        => values.TryGetValue(key, out var items) && items is null ? actual is null : actual is not null && actual.SequenceEqual([7, .. items ?? []]);

    private static bool HasItems(Dictionary<string, List<int>?> values, string key, List<int>? actual)
        => values.TryGetValue(key, out var items) && items is not null ? actual is not null && actual.SequenceEqual(items) : actual is null;

    private static Dictionary<string, T?>? Capture<T>(Func<Dictionary<string, T?>?> read)
        where T : class
    {
        try
        {
            return read() ?? [];
        }
        catch (YamlException)
        {
            return null;
        }
    }

    public static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        string[] documents =
        [
            "x: {<<: {a: 1, b: 2}, b: 3}\n",
            "x: {<<: {<<: {a: 1}, a: 2}}\n",
            "x: {<<: {a: 2, <<: {a: 1, b: 1}}}\n",
            "x: {<<: [{<<: {a: 1}, a: 2}, {a: 3, b: 3}], c: 4}\n",
            "x: {<<: {a: 1, a: 2}}\n",
            "x: {a: 1, <<: {a: 2, a: 3}, b: 1}\n",
            "base: &a\n  a: 1\n  b: 1\nmid: &b\n  <<: *a\n  a: 2\nx:\n  <<: *b\n",
            "base: &a {a: 1}\nx: {<<: [*a, {b: 2}], c: 3}\ny: *a\n",
            "x: {<<: ~, a: 1}\ny: ~\n",
            "x: {\"<<\": 1, !!merge <<: {a: 1}}\n",
            "x: {<<: {a: [1], b: [2]}, a: [3]}\n",
            "x: {<<: [{<<: {a: [1]}, a: [2]}, {a: [3], b: [3]}], b: [4]}\n",
            "x: {a: [1], a: [2], <<: {b: [1], b: [2]}}\n",
            "x: {<<: {a: ~, b: [1]}, a: [1], b: ~}\n",
            "x: {<<: {a: [1], c: [2]}, a: [3]}\n",
            "x: {<<: {c: [1], b: [2]}, c: [3]}\n",
            "m0: &a {a: 1}\nm1: &b {<<: *a, b: 2}\nm2: &c {<<: *b, c: 3}\nm3: {<<: *c}\nm4: {<<: [*c, *b]}\n",
            "m0: &a {a: 1}\nm1: &b {<<: *a}\nm2: {<<: *b}\nm3: &a {a: 2}\nm4: {<<: *b}\nm5: {<<: *b}\n",
            "m0: {a: &a 1}\nm1: &b {a: *a}\nm2: {<<: *b}\nm3: {a: &a 2}\nm4: {<<: *b}\n",
            "m0: &a {a: 1, b: 2}\nm1: &b {c: 3, <<: [*a, {a: 4, <<: {b: 5}}], b: 6}\nm2: {b: 7, <<: *b}\nm3: {<<: [*b, *a], a: 8}\n",
            "m0: &a {a: 1}\nm1: &b {<<: *a}\nm2: &a {<<: *b}\nm3: &b {<<: *a}\nm4: {<<: *b}\n",
        ];

        for (var i = 0; i < documents.Length; i++)
        {
            foreach (byte option in (byte[])[0, 1, 2, 70, 142])
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"merge-{i}-{option}"), [option], documents[i]);
            }
        }
    }

    internal sealed class MergeTarget
    {
        [YamlPropertyName("a")]
        public int? A { get; set; }

        [YamlPropertyName("b")]
        public int? B { get; set; }

        [YamlPropertyName("c")]
        public int? C { get; set; }
    }

    internal sealed class MergePopulated
    {
        [YamlPropertyName("a")]
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public List<int>? A { get; set; } = [7];

        [YamlPropertyName("b")]
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public List<int>? B { get; set; } = [7];
    }

    internal sealed class MergePopulatedRecord(List<int>? c = null)
    {
        // The type of the values of the dictionary the record is compared with: another one rejects documents that it reads
        [YamlPropertyName("c")]
        [YamlIgnore(Condition = YamlIgnoreCondition.WhenWriting)]
        public List<int>? C { get; } = c;

        [YamlPropertyName("a")]
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public List<int>? A { get; set; } = [7];

        [YamlPropertyName("b")]
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public List<int>? B { get; set; } = [7];
    }

    internal sealed class UnsharedDictionary : Dictionary<string, string?>
    {
        public UnsharedDictionary()
            : base(StringComparer.Ordinal)
        {
        }
    }

    internal sealed class UnsharedIntDictionary : Dictionary<string, int>
    {
        public UnsharedIntDictionary()
            : base(StringComparer.Ordinal)
        {
        }
    }

    internal sealed class UnsharedUntypedDictionary : Dictionary<string, object?>
    {
        public UnsharedUntypedDictionary()
            : base(StringComparer.Ordinal)
        {
        }
    }

    internal sealed record MergeRecord([property: YamlPropertyName("a")] int? A = null, [property: YamlPropertyName("b")] int? B = null, [property: YamlPropertyName("c")] int? C = null);

    internal sealed class MergeExtensible
    {
        [YamlPropertyName("a")]
        public int? A { get; set; }

        [YamlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }
}
