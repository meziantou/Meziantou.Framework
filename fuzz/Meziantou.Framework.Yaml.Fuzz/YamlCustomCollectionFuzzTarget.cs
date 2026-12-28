using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>
/// The custom read-only collections, the types of F# and the binary values read the same values with the reflection-based serializer and with
/// the source-generated one, or both report an error. What they read is written to YAML that reads back to the same values.
/// </summary>
internal static class YamlCustomCollectionFuzzTarget
{
    public static readonly string[] Tokens =
    [
        "Sequence", "Struct", "NullableStruct", "Dictionary", "IntDictionary", "List", "Set", "Map", "Option", "TextOption", "ValueOption", "ListOption",
        "Bytes", "!!binary ", "AQID", "AQ==", "Choice1Of3", "Choice2Of3", "Choice3Of3", "Item", "Ok", "Error", "null", "~", "<<", "&a ", "*a", ": ", "- ", "{", "}", "[", "]", ", ", "\n", "  ", "\"", "'", "1", "a",
    ];

    // The number of entries must not change: the first byte of the seeds and of the regressions picks one
    private static readonly YamlSerializerOptions[] Options =
    [
        new() { MaxDepth = 64 },
        new() { MaxDepth = 64, ReferenceHandling = YamlReferenceHandling.Preserve },
        new() { MaxDepth = 64, ReferenceHandling = YamlReferenceHandling.PreserveMinimal, DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins },
        new() { MaxDepth = 64, PropertyNameCaseInsensitive = true, DuplicateKeyHandling = YamlDuplicateKeyHandling.FirstWins },
    ];

    [FuzzTarget("yaml-deserialize-custom-collections")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    public static void Run(byte optionsIndex, string yaml)
    {
        var options = FuzzReader.Pick(Options, optionsIndex);
        var generatedOptions = new CustomCollectionFuzzContext(options).Options;

        var reflection = RoundTrip<CustomCollectionPayload>(yaml, options);
        var generated = RoundTrip<CustomCollectionPayload>(yaml, generatedOptions);
        FuzzAssert.Equal(reflection, generated, "The reflection-based and the source-generated serializers read different values");

        // The source generator does not support the discriminated unions
        _ = RoundTrip<FSharpChoice<int, string, FSharpList<int>>[]>(yaml, options);
        _ = RoundTrip<FSharpResult<int, string>[]>(yaml, options);
    }

    private static string? RoundTrip<T>(string yaml, YamlSerializerOptions options)
    {
        T? value;
        try
        {
            value = YamlSerializer.Deserialize<T>(yaml, options);
        }
        catch (YamlException)
        {
            return null;
        }

        var written = YamlSerializer.Serialize(value, options);
        FuzzAssert.Equal(written, YamlSerializer.Serialize(YamlSerializer.Deserialize<T>(written, options), options), "The written YAML reads back to other values");
        return written;
    }

    public static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        string[] documents =
        [
            "Sequence: [1, 2]\nStruct: [3]\nNullableStruct: [4]\nDictionary: {a: [5]}\nIntDictionary: {1: b}\n",
            "Sequence: null\nStruct: []\nNullableStruct: null\nDictionary: {}\nIntDictionary: null\n",
            "List: [a, b]\nSet: [2, 1, 2]\nMap: {b: 1, a: 2}\nOption: 3\nTextOption: 'null'\nValueOption: 0\nListOption: [1]\n",
            "List: []\nSet: []\nMap: {}\nOption: null\nTextOption: ~\nValueOption: null\nListOption: []\n",
            "Dictionary: {a: &a [1], b: *a}\nSequence: *a\n",
            "Map: {<<: {a: 1}, b: 2}\n",
            "- Choice1Of3: 1\n- Choice2Of3: a\n- Choice3Of3: [1, 2]\n",
            "- Ok: 1\n- Error: a\n",
            "Bytes: !!binary AQID\n",
            "Bytes: !!binary |\n  AQID\n  BA==\n",
            "Bytes: !!binary\nSequence: !!binary AQ==\n",
            "Bytes: [1, 0xFF]\n",
        ];

        for (var i = 0; i < Options.Length; i++)
        {
            for (var j = 0; j < documents.Length; j++)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"custom-collections-{j}-{i}"), [(byte)i], documents[j]);
            }
        }
    }

    internal sealed class CustomCollectionPayload
    {
        public CustomSequence? Sequence { get; set; }

        public CustomStructSequence Struct { get; set; }

        public CustomStructSequence? NullableStruct { get; set; }

        public CustomDictionary<string, CustomSequence>? Dictionary { get; set; }

        public CustomDictionary<int, string>? IntDictionary { get; set; }

        public byte[]? Bytes { get; set; }

        public FSharpList<string>? List { get; set; }

        public FSharpSet<int>? Set { get; set; }

        public FSharpMap<string, int>? Map { get; set; }

        public FSharpOption<int>? Option { get; set; }

        public FSharpOption<string>? TextOption { get; set; }

        public FSharpValueOption<int> ValueOption { get; set; }

        public FSharpOption<FSharpList<int>>? ListOption { get; set; }
    }

    internal sealed class CustomSequence(IEnumerable<int> values) : IReadOnlyCollection<int>
    {
        private readonly int[] _values = [.. values];

        public int Count => _values.Length;

        public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)_values).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal readonly struct CustomStructSequence(int[] values) : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)(values ?? [])).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class CustomDictionary<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> values) : IReadOnlyDictionary<TKey, TValue>
        where TKey : notnull
    {
        public TValue this[TKey key] => values[key];

        public IEnumerable<TKey> Keys => values.Keys;

        public IEnumerable<TValue> Values => values.Values;

        public int Count => values.Count;

        public bool ContainsKey(TKey key) => values.ContainsKey(key);

        public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value) => values.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
