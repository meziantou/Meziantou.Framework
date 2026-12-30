#pragma warning disable MA0048 // File name must match type name
using System.Globalization;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlMergeKeyTests
{
    [Fact]
    public void ReadmeExample_MergeAlias()
    {
        var yaml = """
            defaults: &defaults
              timeout: 30
              retries: 2

            prod:
              <<: *defaults
              timeout: 60   # wins over the merged value
            """;

        #region YamlMergeKey_Alias
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        var config = YamlSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(yaml, options);

        Assert.Equal(60, config!["prod"]["timeout"]);
        Assert.Equal(2, config["prod"]["retries"]);
        #endregion
    }

    [Fact]
    public void Documentation_MergeAlias()
    {
        #region YamlMergeKey_Defaults
        var yaml = """
            defaults: &defaults
              timeout: 30
              retries: 2

            prod:
              <<: *defaults
              timeout: 60   # wins over the merged value
            """;

        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        var config = YamlSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(yaml, options);

        Assert.Equal(60, config!["prod"]["timeout"]);
        Assert.Equal(2, config["prod"]["retries"]);
        #endregion
    }

    [Fact]
    public void Deserialize_Object_ShouldApplyMergeKey()
    {
        var yaml =
            "<<: { A: 1, B: 2 }\n" +
            "B: 3\n";

        var result = YamlSerializer.Deserialize<MergePayload>(yaml);

        Assert.NotNull(result);
        Assert.Equal(1, result.A);
        Assert.Equal(3, result.B);
    }

    [Fact]
    public void Deserialize_Dictionary_ShouldApplyMergeKey()
    {
        var yaml =
            "<<: { a: 1, b: 2 }\n" +
            "b: 5\n";

        var result = YamlSerializer.Deserialize<Dictionary<string, int>>(yaml);

        Assert.NotNull(result);
        Assert.Equal(1, result["a"]);
        Assert.Equal(5, result["b"]);
    }

    [Fact]
    public void Deserialize_Dictionary_ShouldApplyMergeSequenceInOrder()
    {
        var yaml =
            "<<:\n" +
            "  - { a: 1 }\n" +
            "  - { a: 2, b: 3 }\n" +
            "c: 4\n";

        var result = YamlSerializer.Deserialize<Dictionary<string, int>>(yaml);

        Assert.NotNull(result);
        // The merge extension gives mappings earlier in the sequence precedence over later ones.
        Assert.Equal(1, result["a"]);
        Assert.Equal(3, result["b"]);
        Assert.Equal(4, result["c"]);
    }

    [Fact]
    public void Deserialize_MergeKey_ShouldBeIgnoredForJsonSchema()
    {
        var yaml =
            "<<: { A: 1, B: 2 }\n" +
            "B: 3\n";

        var result = YamlSerializer.Deserialize<MergePayload>(yaml, new YamlSerializerOptions { Schema = YamlSchemaKind.Json });

        Assert.NotNull(result);
        Assert.Equal(0, result.A);
        Assert.Equal(3, result.B);
    }

    [Fact]
    public void Deserialize_Object_ShouldApplyMergeAlias()
    {
        var yaml =
            "Defaults: &d\n" +
            "  Timeout: 30\n" +
            "  Retries: 2\n" +
            "Prod:\n" +
            "  <<: *d\n" +
            "  Timeout: 60\n";

        var result = YamlSerializer.Deserialize<Config>(yaml, PreserveOptions);

        Assert.NotNull(result);
        Assert.NotNull(result.Defaults);
        Assert.Equal(30, result.Defaults.Timeout);
        Assert.Equal(2, result.Defaults.Retries);
        Assert.NotNull(result.Prod);
        Assert.Equal(60, result.Prod.Timeout);
        Assert.Equal(2, result.Prod.Retries);
        Assert.NotSame(result.Defaults, result.Prod);
    }

    [Fact]
    public void Deserialize_Object_ShouldApplyMergeAlias_WhenLocalKeyIsBeforeMergeKey()
    {
        var yaml =
            "Defaults: &d\n" +
            "  Timeout: 30\n" +
            "  Retries: 2\n" +
            "Prod:\n" +
            "  Timeout: 60\n" +
            "  <<: *d\n";

        var result = YamlSerializer.Deserialize<Config>(yaml, PreserveOptions);

        Assert.NotNull(result?.Prod);
        Assert.Equal(60, result.Prod.Timeout);
        Assert.Equal(2, result.Prod.Retries);
    }

    [Fact]
    public void Deserialize_Object_ShouldApplyMergeSequenceMixingAliasesAndMappings()
    {
        var yaml =
            "Defaults: &d\n" +
            "  Timeout: 30\n" +
            "  Retries: 2\n" +
            "Prod:\n" +
            "  <<:\n" +
            "    - *d\n" +
            "    - { Retries: 5, Name: from-mapping }\n" +
            "  Timeout: 60\n";

        var result = YamlSerializer.Deserialize<Config>(yaml, PreserveOptions);

        // The alias comes first in the merge sequence, so its Retries wins over the one of the later mapping.
        Assert.NotNull(result?.Prod);
        Assert.Equal(60, result.Prod.Timeout);
        Assert.Equal(2, result.Prod.Retries);
        Assert.Equal("from-mapping", result.Prod.Name);
    }

    [Fact]
    public void Deserialize_ObjectWithConstructor_ShouldApplyMergeAlias()
    {
        var yaml =
            "Defaults: &d\n" +
            "  Timeout: 30\n" +
            "  Retries: 2\n" +
            "Prod:\n" +
            "  <<: *d\n" +
            "  Timeout: 60\n";

        var result = YamlSerializer.Deserialize<RecordConfig>(yaml, PreserveOptions);

        Assert.NotNull(result?.Prod);
        Assert.Equal(60, result.Prod.Timeout);
        Assert.Equal(2, result.Prod.Retries);
    }

    [Fact]
    public void Deserialize_Object_ShouldApplyMergeAliasFromDictionaryAnchor()
    {
        var yaml =
            "Defaults: &d\n" +
            "  Timeout: 30\n" +
            "  Retries: 2\n" +
            "Prod:\n" +
            "  <<: *d\n" +
            "  Timeout: 60\n";

        var result = YamlSerializer.Deserialize<DictionaryDefaultsConfig>(yaml, PreserveOptions);

        Assert.NotNull(result?.Prod);
        Assert.Equal(60, result.Prod.Timeout);
        Assert.Equal(2, result.Prod.Retries);
    }

    [Fact]
    public void Deserialize_PopulatedObject_ShouldApplyMergeAlias()
    {
        var yaml =
            "Defaults: &d\n" +
            "  Timeout: 30\n" +
            "  Retries: 2\n" +
            "  Name: from-alias\n" +
            "Prod:\n" +
            "  <<: *d\n" +
            "  Timeout: 60\n";

        var result = YamlSerializer.Deserialize<PopulateConfig>(yaml, PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal(60, result.Prod.Timeout);
        Assert.Equal(2, result.Prod.Retries);
        Assert.Equal("from-alias", result.Prod.Name);
    }

    [Fact]
    public void Deserialize_Object_ShouldThrowForMergeAliasWhenReferenceHandlingIsNotPreserve()
    {
        var yaml =
            "Defaults: &d\n" +
            "  Timeout: 30\n" +
            "Prod:\n" +
            "  <<: *d\n";

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Config>(yaml));

        Assert.Contains("ReferenceHandling", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAlias_MergesTheEntriesOfTheAnchoredMappingNode(bool useSourceGeneration)
    {
        var yaml =
            "Defaults: &d { A: 1 }\n" +
            "Other: &e { A: 3, B: 4 }\n" +
            "Prod: { <<: [*d, *e] }\n" +
            "Record: { <<: *e, A: 9 }\n" +
            "InitOnly: { <<: [*d, *e] }\n" +
            "Map: { <<: [*d, *e] }\n" +
            "Untyped: { <<: *e, C: 5 }\n" +
            "Any: { <<: *d }\n";

        var result = DeserializeWithPreserve<MergeAliasRoot>(yaml, useSourceGeneration);

        // Defaults was deserialized with B = 0, but its mapping node has no B, so the later mapping provides it.
        Assert.NotNull(result);
        Assert.Equal(1, result.Prod!.A);
        Assert.Equal(4, result.Prod.B);
        Assert.Equal(9, result.Record!.A);
        Assert.Equal(4, result.Record.B);
        Assert.Equal(1, result.InitOnly!.A);
        Assert.Equal(4, result.InitOnly.B);
        Assert.Equal(new Dictionary<string, int>(StringComparer.Ordinal) { ["A"] = 1, ["B"] = 4 }, result.Map!);
        Assert.Equal(3L, result.Untyped!["A"]);
        Assert.Equal(4L, result.Untyped["B"]);
        Assert.Equal(5L, result.Untyped["C"]);
        Assert.Equal(1L, Assert.IsType<Dictionary<object, object?>>(result.Any)["A"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAlias_ReplaysNestedMergeAliases(bool useSourceGeneration)
    {
        var yaml =
            "Defaults: &b { A: 1 }\n" +
            "Other: &m { <<: *b, B: 2 }\n" +
            "Prod: { <<: *m }\n" +
            "Map: { <<: *m }\n";

        var result = DeserializeWithPreserve<MergeAliasRoot>(yaml, useSourceGeneration);

        Assert.NotNull(result);
        Assert.Equal(1, result.Prod!.A);
        Assert.Equal(2, result.Prod.B);
        Assert.Equal(new Dictionary<string, int>(StringComparer.Ordinal) { ["A"] = 1, ["B"] = 2 }, result.Map!);
    }

    [Theory]
    [InlineData(false, "Defaults: &d 1\nProd: { <<: *d }\n")]
    [InlineData(false, "Map: &d { A: 1 }\nUntyped: &s [1]\nProd: { <<: *s }\n")]
    [InlineData(false, "Prod: { <<: *unknown }\n")]
    [InlineData(false, "Prod: &s { <<: *s }\n")]
    [InlineData(false, "Map: &s { <<: [*s] }\n")]
    [InlineData(true, "Defaults: &d 1\nProd: { <<: *d }\n")]
    [InlineData(true, "Map: &d { A: 1 }\nUntyped: &s [1]\nProd: { <<: *s }\n")]
    [InlineData(true, "Prod: { <<: *unknown }\n")]
    [InlineData(true, "Prod: &s { <<: *s }\n")]
    [InlineData(true, "Map: &s { <<: [*s] }\n")]
    public void Deserialize_MergeAlias_ThatDoesNotReferToAnEarlierMappingThrows(bool useSourceGeneration, string yaml)
    {
        Assert.Throws<YamlException>(() => DeserializeWithPreserve<MergeAliasRoot>(yaml, useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAlias_IsBoundedByMaxAliasExpansionNodeCount(bool useSourceGeneration)
    {
        var yaml =
            "a: &a { x1: 1, x2: 2, x3: 3 }\n" +
            "b: &b { <<: [*a, *a, *a] }\n" +
            "c: { <<: [*b, *b, *b] }\n";

        var exception = Assert.Throws<YamlException>(() => DeserializeWithPreserve<Dictionary<string, Dictionary<string, int>>>(yaml, useSourceGeneration, maxAliasExpansionNodeCount: 30));
        Assert.Contains("alias expansion", exception.Message, StringComparison.Ordinal);

        var result = DeserializeWithPreserve<Dictionary<string, Dictionary<string, int>>>(yaml, useSourceGeneration, maxAliasExpansionNodeCount: 200);
        Assert.NotNull(result);
        Assert.Equal(3, result["c"]["x3"]);
    }

    [Theory]
    [InlineData(false, "<<: {<<: {A: 1}, A: 2}")]
    [InlineData(false, "<<: {A: 2, <<: {A: 1}}")]
    [InlineData(false, "<<: {<<: {<<: {A: 0}, A: 1}, A: 2}")]
    [InlineData(false, "<<: [{<<: {A: 1}, A: 2}, {A: 3}]")]
    [InlineData(false, "<<: [{<<: {A: 2}}, {A: 3}]")]
    [InlineData(false, "<<: {<<: [{A: 0}, {A: 1}], A: 2}")]
    [InlineData(false, "A: 2\n<<: {<<: {A: 0}, A: 1}")]
    [InlineData(false, "<<: {<<: {A: 0}, A: 1}\nA: 2")]
    [InlineData(true, "<<: {<<: {A: 1}, A: 2}")]
    [InlineData(true, "<<: {A: 2, <<: {A: 1}}")]
    [InlineData(true, "<<: {<<: {<<: {A: 0}, A: 1}, A: 2}")]
    [InlineData(true, "<<: [{<<: {A: 1}, A: 2}, {A: 3}]")]
    [InlineData(true, "<<: [{<<: {A: 2}}, {A: 3}]")]
    [InlineData(true, "<<: {<<: [{A: 0}, {A: 1}], A: 2}")]
    [InlineData(true, "A: 2\n<<: {<<: {A: 0}, A: 1}")]
    [InlineData(true, "<<: {<<: {A: 0}, A: 1}\nA: 2")]
    public void Deserialize_NestedMerge_TheKeysOfTheMappingThatContainsItWin(bool useSourceGeneration, string yaml)
    {
        foreach (var duplicateKeyHandling in Enum.GetValues<YamlDuplicateKeyHandling>())
        {
            Assert.Equal(2, Read<MergePayload>()!.A);
            Assert.Equal(2, Read<MergeExtensible>()!.Extra!["A"]);
            Assert.Equal(2, Read<MergeOverrides>()!.A);
            Assert.Equal(2, Read<Dictionary<string, object?>>()!["A"]);
            Assert.Equal(2, Read<Dictionary<string, int>>()!["A"]);

            // The record needs a value for B
            Assert.Equal(2, YamlSerializer.Deserialize<MergeRecord>("B: 5\n" + yaml, CreateOptions())!.A);

            T? Read<T>() => YamlSerializer.Deserialize<T>(yaml, CreateOptions());

            YamlSerializerOptions CreateOptions() => useSourceGeneration
                ? MergeKeyYamlContext.Default.CreateOptions(o => o with { DuplicateKeyHandling = duplicateKeyHandling })
                : new() { DuplicateKeyHandling = duplicateKeyHandling };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAlias_ToADefaultThatExtendsAnotherOne(bool useSourceGeneration)
    {
        var yaml =
            "Defaults: &base\n" +
            "  A: 1\n" +
            "  B: 1\n" +
            "Other: &other\n" +
            "  <<: *base\n" +
            "  A: 2\n" +
            "Prod:\n" +
            "  <<: *other\n" +
            "Record:\n" +
            "  <<: *other\n" +
            "InitOnly:\n" +
            "  <<: *other\n";

        var result = DeserializeWithPreserve<MergeAliasRoot>(yaml, useSourceGeneration)!;

        Assert.Equal(2, result.Prod!.A);
        Assert.Equal(1, result.Prod.B);
        Assert.Equal(new MergeRecord(B: 1, A: 2), result.Record);
        Assert.Equal(2, result.InitOnly!.A);
        Assert.Equal(1, result.InitOnly.B);
    }

    [Theory]
    [InlineData(false, "<<: {A: 2, A: 3}", 2, 3)]
    [InlineData(false, "<<: {<<: {A: 1}, A: 2, A: 3}", 2, 3)]
    [InlineData(false, "<<: [{A: 2, A: 3}, {A: 4}]", 2, 3)]
    [InlineData(false, "A: 1\n<<: {A: 2, A: 3}", 1, 1)]
    [InlineData(true, "<<: {A: 2, A: 3}", 2, 3)]
    [InlineData(true, "<<: {<<: {A: 1}, A: 2, A: 3}", 2, 3)]
    [InlineData(true, "<<: [{A: 2, A: 3}, {A: 4}]", 2, 3)]
    [InlineData(true, "A: 1\n<<: {A: 2, A: 3}", 1, 1)]
    public void Deserialize_DuplicateKeysOfAMergedMapping_FollowDuplicateKeyHandling(bool useSourceGeneration, string yaml, int firstWins, int lastWins)
    {
        AssertHandling<MergePayload>("", value => value.A);
        AssertHandling<MergeRecord>("B: 5\n", value => value.A);
        AssertHandling<Dictionary<string, int>>("", value => value["A"]);
        AssertHandling<MergeExtensible>("", value => Convert.ToInt32(value.Extra!["A"], CultureInfo.InvariantCulture));

        void AssertHandling<T>(string prefix, Func<T, int> getValue)
        {
            var exception = Assert.Throws<YamlException>(() => Read<T>(YamlDuplicateKeyHandling.Error));
            Assert.Contains("Duplicate mapping key 'A'", exception.Message, StringComparison.Ordinal);
            Assert.Equal(firstWins, getValue(Read<T>(YamlDuplicateKeyHandling.FirstWins)!));
            Assert.Equal(lastWins, getValue(Read<T>(YamlDuplicateKeyHandling.LastWins)!));

            TValue? Read<TValue>(YamlDuplicateKeyHandling duplicateKeyHandling) => useSourceGeneration
                ? YamlSerializer.Deserialize<TValue>(prefix + yaml, MergeKeyYamlContext.Default.CreateOptions(o => o with { DuplicateKeyHandling = duplicateKeyHandling }))
                : YamlSerializer.Deserialize<TValue>(prefix + yaml, new YamlSerializerOptions { DuplicateKeyHandling = duplicateKeyHandling });
        }
    }

    // The mapping of an alias is read once for all the merge keys of the dictionaries of strings, but not for the ones of a
    // type that inherits from the dictionary: both must read the same entries in the same order, and report the same errors
    [Theory]
    [InlineData("a: &a {x: 1, y: 2}\nb: &b {<<: *a, y: 3, z: 4}\nc: &c {w: 0, <<: *b, x: 5}\nd: {<<: [*c, *a], y: ~}\ne: {<<: *c}\nf: {<<: *b, <<: *c}\n")]
    [InlineData("a: &a {x: 1}\nb: &b {<<: *a}\nc: {<<: *b}\na2: &a {x: 2, y: 2}\nd: {<<: *b}\ne: {<<: *b}\n")]
    [InlineData("s: {k: &s 1}\na: &a {x: *s}\nb: {<<: *a}\nt: {k: &s 2}\nc: {<<: *a}\nd: {<<: *a}\n")]
    [InlineData("a: &a {x: 1}\nb: &b {<<: *a}\nc: {<<: *b}\nt: {k: &a text}\nd: {<<: *b}\n")]
    [InlineData("a: &a {x: 1}\nb: &b {<<: [&a {x: 2}, {y: 3}]}\nc: {<<: *b}\nd: {<<: [*a, *b, *a]}\ne: {<<: *b}\n")]
    [InlineData("a: &a {x: 1, X: 2, <<: ~}\nb: {X: 3, <<: *a}\nc: {<<: *a, x: 4}\n")]
    [InlineData("a: &a {x: 1, x: 2}\nb: &b {<<: *a, x: 3, x: 4}\nc: {<<: *b}\nd: {<<: *b}\n")]
    [InlineData("a: &a {x: 1}\nb: {<<: *a}\nc: &c {<<: *c}\n")]
    [InlineData("a: &a {x: 1}\nb: {<<: *a}\nc: {<<: *unknown}\n")]
    public void Deserialize_MergeAliasesInDictionariesOfStrings_ReadTheSameEntriesWhenTheyAreShared(string yaml)
    {
        foreach (var duplicateKeyHandling in Enum.GetValues<YamlDuplicateKeyHandling>())
        {
            CheckSharedMerges(yaml, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, DuplicateKeyHandling = duplicateKeyHandling });
            CheckSharedMerges(yaml, new YamlSerializerOptions { DuplicateKeyHandling = duplicateKeyHandling });
        }
    }

    [Fact]
    public void Deserialize_SharedMergeAliases_CountTowardsTheLimitsAsIfTheyWereRead()
    {
        var chain = "m0: &m0 {k: v}\n"
            + string.Concat(Enumerable.Range(1, 10).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: &m{i} {{<<: *m{i - 1}, k{i}: v}}\n")));
        var star = "a: &a {x: 1}\nb: &b {<<: [*a, *a], y: 2}\n" + string.Concat(Enumerable.Range(1, 5).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: {{<<: [*b, *a]}}\n")));

        // The alias to the long text, which counts, is read right after the merged mapping
        var longText = "s: {k: &s " + new string('z', 1000) + "}\na: &a {x: 1}\n" + string.Concat(Enumerable.Range(1, 4).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: {{<<: *a, *s : v}}\n")));

        foreach (var yaml in new[] { chain, star, longText })
        {
            var succeeded = false;
            for (var limit = 1; !succeeded; limit++)
            {
                succeeded = CheckSharedMerges(yaml, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, MaxAliasExpansionNodeCount = limit });
            }

            succeeded = false;
            for (var maxDepth = 1; !succeeded; maxDepth++)
            {
                succeeded = CheckSharedMerges(yaml, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, MaxDepth = maxDepth });
            }
        }
    }

    private static bool CheckSharedMerges(string yaml, YamlSerializerOptions options)
    {
        var expected = Capture<UnsharedDictionary>(yaml, options, out var expectedError);
        var actual = Capture<Dictionary<string, string?>>(yaml, options, out var actualError);
        Assert.Equal(expectedError?.Replace(typeof(UnsharedDictionary).ToString(), typeof(Dictionary<string, string>).ToString(), StringComparison.Ordinal), actualError);
        Assert.Equal(expected, actual);
        return actual is not null;

        static string[]? Capture<T>(string yaml, YamlSerializerOptions options, out string? error)
            where T : Dictionary<string, string?>
        {
            try
            {
                error = null;
                return [.. YamlSerializer.Deserialize<Dictionary<string, T>>(yaml, options)!.SelectMany(mapping => mapping.Value.Select(entry => mapping.Key + "." + entry.Key + "=" + (entry.Value ?? "<null>")))];
            }
            catch (YamlException exception)
            {
                error = exception.Message;
                return null;
            }
        }
    }

    internal sealed class UnsharedDictionary : Dictionary<string, string?>
    {
        public UnsharedDictionary()
            : base(StringComparer.Ordinal)
        {
        }
    }

    // A dictionary of the BCL and an object read the mappings that their merge keys refer to once, but not a type that
    // inherits from the dictionary: they must have the same values, and report the same errors at the same position
    [Theory]
    [InlineData(false, "a: &a {x: 1, y: 2}\nb: &b {<<: *a, y: 3, z: 4}\nc: &c {w: 0, <<: *b, x: 5}\nd: {<<: [*c, *a], y: 7}\ne: {y: 8, <<: *c}\nf: {<<: *b, <<: *c}\n")]
    [InlineData(true, "a: &a {x: 1, y: 2}\nb: &b {<<: *a, y: 3, z: 4}\nc: &c {w: 0, <<: *b, x: 5}\nd: {<<: [*c, *a], y: 7}\ne: {y: 8, <<: *c}\nf: {<<: *b, <<: *c}\n")]
    [InlineData(false, "a: &a {x: 1}\nb: &b {<<: [*a, {y: 2, <<: {z: 3, x: 4}}], z: 5}\nc: {<<: *b}\nd: &d {z: 6, <<: *b, y: 7}\ne: {<<: *d}\nf: {<<: [*d, *b]}\n")]
    [InlineData(true, "a: &a {x: 1}\nb: &b {<<: [*a, {y: 2, <<: {z: 3, x: 4}}], z: 5}\nc: {<<: *b}\nd: &d {z: 6, <<: *b, y: 7}\ne: {<<: *d}\nf: {<<: [*d, *b]}\n")]
    [InlineData(false, "a: &a {x: 1}\nb: &b {<<: *a}\nc: {<<: *b}\na2: &a {x: 2, y: 2}\nd: {<<: *b}\ne: {<<: *b}\n")]
    [InlineData(true, "a: &a {x: 1}\nb: &b {<<: *a}\nc: {<<: *b}\na2: &a {x: 2, y: 2}\nd: {<<: *b}\ne: {<<: *b}\n")]
    [InlineData(false, "s: {w: &s 1}\na: &a {x: *s}\nb: &b {<<: *a}\nc: {<<: *b}\nt: {w: &s 2}\nd: {<<: *b}\n")]
    [InlineData(true, "s: {w: &s 1}\na: &a {x: *s}\nb: &b {<<: *a}\nc: {<<: *b}\nt: {w: &s 2}\nd: {<<: *b}\n")]
    [InlineData(false, "a: &a {x: 1, <<: ~}\nb: &b {<<: [*a, &a {y: 2}], z: 3}\nc: {<<: *b}\nd: {<<: [*a, *b]}\n")]
    [InlineData(true, "a: &a {x: 1, <<: ~}\nb: &b {<<: [*a, &a {y: 2}], z: 3}\nc: {<<: *b}\nd: {<<: [*a, *b]}\n")]
    [InlineData(false, "a: &a {x: 1}\nb: &b {<<: *a, y: 1, y: 2}\nc: {<<: *b}\nd: {<<: *b}\n")]
    [InlineData(true, "a: &a {x: 1}\nb: &b {<<: *a, y: 1, y: 2}\nc: {<<: *b}\nd: {<<: *b}\n")]
    [InlineData(false, "a: &a {x: 1}\nb: &b {<<: *a}\nc: {<<: *b}\nd: &d {<<: *d}\n")]
    [InlineData(true, "a: &a {x: 1}\nb: &b {<<: *a}\nc: {<<: *b}\nd: &d {<<: *d}\n")]
    [InlineData(false, "a: &a {x: 1}\nb: &b {<<: *a}\na2: &a {<<: *b}\nb2: &b {<<: *a}\nc: {<<: *b}\n")]
    [InlineData(true, "a: &a {x: 1}\nb: &b {<<: *a}\na2: &a {<<: *b}\nb2: &b {<<: *a}\nc: {<<: *b}\n")]
    public void Deserialize_MergeAliases_ReadTheSameValuesWhenTheirMappingsAreReadOnce(bool useSourceGeneration, string yaml)
    {
        foreach (var duplicateKeyHandling in Enum.GetValues<YamlDuplicateKeyHandling>())
        {
            CheckMergeTargets(yaml, useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, DuplicateKeyHandling = duplicateKeyHandling });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAliasesReadOnce_CountTowardsTheLimitsAsIfTheyWereReplayed(bool useSourceGeneration)
    {
        var chain = "m0: &m0 {x: 1}\n"
            + string.Concat(Enumerable.Range(1, 10).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: &m{i} {{<<: *m{i - 1}, y: {i}}}\n")));
        var star = "a: &a {x: 1}\nb: &b {<<: [*a, *a, {<<: *a}], y: 2}\n" + string.Concat(Enumerable.Range(1, 5).Select(i => string.Create(CultureInfo.InvariantCulture, $"m{i}: {{<<: [*b, *a]}}\n")));
        foreach (var yaml in new[] { chain, star })
        {
            var limit = 1;
            while (!CheckMergeTargets(yaml, useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, MaxAliasExpansionNodeCount = limit }))
            {
                limit++;
            }

            var maxDepth = 1;
            while (!CheckMergeTargets(yaml, useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, MaxDepth = maxDepth }))
            {
                maxDepth++;
            }

            Assert.True(limit > 10);
            Assert.True(maxDepth > 3);
        }
    }

    private static bool CheckMergeTargets(string yaml, bool useSourceGeneration, YamlSerializerOptions options)
    {
        var context = useSourceGeneration ? new MergeKeyYamlContext(options) : null;
        var expected = Read<UnsharedUntypedDictionary>(value => value, out var expectedError);
        Check<Dictionary<string, object?>>(value => value);
        Check<Dictionary<string, int>>(value => value.Select(entry => KeyValuePair.Create(entry.Key, (object?)entry.Value)));
        Check<Dictionary<string, string?>>(value => value.Select(entry => KeyValuePair.Create(entry.Key, (object?)entry.Value)));
        Check<OrderedDictionary<string, object?>>(value => value);

        // The members have no order
        expected = expected?.Order(StringComparer.Ordinal).ToArray();
        Check<MergeMembers>(value => GetMembers(value.X, value.Y, value.Z, value.W));
        Check<MergeMembersRecord>(value => GetMembers(value.X, value.Y, value.Z, value.W));
        return expected is not null;

        void Check<T>(Func<T, IEnumerable<KeyValuePair<string, object?>>> getEntries)
        {
            var actual = Read(getEntries, out var error);
            Assert.Equal(RemoveDuplicateKeyPosition(expectedError), RemoveDuplicateKeyPosition(error));
            Assert.Equal(expected, typeof(T) == typeof(MergeMembers) || typeof(T) == typeof(MergeMembersRecord) ? actual?.Order(StringComparer.Ordinal).ToArray() : actual);
        }

        string[]? Read<T>(Func<T, IEnumerable<KeyValuePair<string, object?>>> getEntries, out string? error)
        {
            try
            {
                error = null;
                var result = context is null ? YamlSerializer.Deserialize<Dictionary<string, T>>(yaml, options) : YamlSerializer.Deserialize<Dictionary<string, T>>(yaml, context);
                return [.. result!.SelectMany(mapping => getEntries(mapping.Value).Select(entry => string.Create(CultureInfo.InvariantCulture, $"{mapping.Key}.{entry.Key}={entry.Value}")))];
            }
            catch (YamlException exception)
            {
                error = exception.Message;
                return null;
            }
        }

        // A dictionary reports the value of the duplicate key, and an object reports the key
        static string? RemoveDuplicateKeyPosition(string? error)
            => error is not null && error.IndexOf("Duplicate mapping key", StringComparison.Ordinal) is >= 0 and var index ? error[index..] : error;

        static IEnumerable<KeyValuePair<string, object?>> GetMembers(object? x, object? y, object? z, object? w)
            => new[] { KeyValuePair.Create("x", x), KeyValuePair.Create("y", y), KeyValuePair.Create("z", z), KeyValuePair.Create("w", w) }.Where(member => member.Value is not null);
    }

    // "Populated" is buffered, to be read after the other members: its alias "*a" always refers to "Populated" itself, which
    // cannot be read. "Buffered" is buffered too, to find its type: it reads the same mapping before, but there the alias "*a"
    // that the mapping contains refers to the last node that has the anchor. These entries must not be used for "Populated".
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAliasInBufferedNode_DoesNotUseTheEntriesThatAnotherAliasRead(bool useSourceGeneration)
    {
        Check<Dictionary<string, string?>>("Strings", node => node.Strings!["Other"]);
        Check<Dictionary<string, object?>>("Untyped", node => node.Untyped!["Other"]);
        Check<MergeNamed>("Named", node => node.Named!.Other);
        Check<UnsharedDictionary>("Unshared", node => node.Unshared!["Other"]);

        void Check<T>(string memberName, Func<MergeBufferedNode, object?> getOther)
            where T : class, new()
        {
            var yaml = "Populated: &a {Name: first, <<: *a}\nBuffered: {$type: node, " + memberName + ": {<<: *a, <<: &a {Name: last, Other: last}}}\n";

            // "Buffered" can be read
            var result = Read<MergeBufferedRoot<T>>("Ignored" + yaml);
            Assert.Equal("last", getOther(Assert.IsType<MergeBufferedNode>(result?.Buffered)));

            var exception = Assert.Throws<YamlException>(() => Read<MergeBufferedRoot<T>>(yaml));
            Assert.Contains("maximum nesting depth of 64", exception.Message, StringComparison.Ordinal);
        }

        T? Read<T>(string yaml)
        {
            var options = PreserveOptions with { DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins };
            return useSourceGeneration ? YamlSerializer.Deserialize<T>(yaml, new MergeKeyYamlContext(options)) : YamlSerializer.Deserialize<T>(yaml, options);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAliases_DoNotShareTheCollectionsOfTheirMappings(bool useSourceGeneration)
    {
        var result = DeserializeWithPreserve<Dictionary<string, Dictionary<string, object?>>>("a: &a {x: [1], y: 1}\nb: {<<: *a}\nc: {<<: *a}\n", useSourceGeneration);

        Assert.NotNull(result);
        var first = Assert.IsType<List<object?>>(result["b"]["x"]);
        var second = Assert.IsType<List<object?>>(result["c"]["x"]);
        Assert.Equal([1], first);
        Assert.Equal([1], second);
        Assert.NotSame(first, second);
        Assert.NotSame(result["a"]["x"], first);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_MergeAliases_CustomConverterReadsTheValuesOfEachMerge(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve, Converters = [new CountingConverter()] };
        const string Yaml = "a: &a {x: v}\nb: {<<: *a}\nc: {<<: *a}\n";
        var result = useSourceGeneration
            ? YamlSerializer.Deserialize<Dictionary<string, Dictionary<string, string?>>>(Yaml, new MergeKeyYamlContext(options))
            : YamlSerializer.Deserialize<Dictionary<string, Dictionary<string, string?>>>(Yaml, options);

        Assert.NotNull(result);
        Assert.Equal("v1", result["a"]["x"]);
        Assert.Equal("v2", result["b"]["x"]);
        Assert.Equal("v3", result["c"]["x"]);
    }

    private sealed class CountingConverter : YamlConverter<string?>
    {
        private int _count;

        public override string? Read(YamlReader reader)
        {
            var value = reader.ScalarValue;
            reader.Read();
            _count++;
            return value + _count.ToString(CultureInfo.InvariantCulture);
        }

        public override void Write(YamlWriter writer, string? value) => writer.WriteString(value);
    }

    internal sealed class UnsharedUntypedDictionary : Dictionary<string, object?>
    {
        public UnsharedUntypedDictionary()
            : base(StringComparer.Ordinal)
        {
        }
    }

    internal sealed class MergeMembers
    {
        [YamlPropertyName("x")]
        public object? X { get; set; }

        [YamlPropertyName("y")]
        public object? Y { get; set; }

        [YamlPropertyName("z")]
        public object? Z { get; set; }

        [YamlPropertyName("w")]
        public object? W { get; set; }
    }

    internal sealed record MergeMembersRecord([property: YamlPropertyName("x")] object? X = null, [property: YamlPropertyName("y")] object? Y = null)
    {
        [YamlPropertyName("z")]
        public object? Z { get; set; }

        [YamlPropertyName("w")]
        public object? W { get; init; }
    }

    internal sealed class MergeNamed
    {
        public string? Name { get; set; }

        public string? Other { get; set; }
    }

    internal sealed class MergeBufferedRoot<T>
        where T : class, new()
    {
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public T Populated { get; } = new();

        public MergeBufferedBase? Buffered { get; set; }
    }

    [YamlPolymorphic]
    [YamlDerivedType(typeof(MergeBufferedNode), "node")]
    internal abstract class MergeBufferedBase;

    internal sealed class MergeBufferedNode : MergeBufferedBase
    {
        public Dictionary<string, string?>? Strings { get; set; }

        public Dictionary<string, object?>? Untyped { get; set; }

        public MergeNamed? Named { get; set; }

        public UnsharedDictionary? Unshared { get; set; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_ChainOfMergeAliases_IsBoundedByMaxDepth(bool useSourceGeneration)
    {
        Assert.Equal(1, Read<Dictionary<string, MergePayload>>(CreateYaml(20))!["last"].A);
        AssertThrows<Dictionary<string, MergePayload>>();
        AssertThrows<Dictionary<string, MergeInitOnlyPayload>>("B");
        AssertThrows<Dictionary<string, Dictionary<string, int>>>();
        AssertThrows<Dictionary<string, Dictionary<int, int>>>("1");
        AssertThrows<Dictionary<string, Dictionary<string, object?>>>();
        AssertThrows<Dictionary<string, object?>>();

        static string CreateYaml(int count, string key = "A")
            => "x0: &a0 {" + key + ": 1}\n"
                + string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"x{i}: &a{i} {{<<: *a{i - 1}}}\n")))
                + string.Create(CultureInfo.InvariantCulture, $"last: {{<<: *a{count}}}\n");

        void AssertThrows<T>(string key = "A")
        {
            var exception = Assert.Throws<YamlException>(() => Read<T>(CreateYaml(5_000, key)));
            Assert.Contains("maximum nesting depth of 64", exception.Message, StringComparison.Ordinal);
        }

        T? Read<T>(string yaml) => DeserializeWithPreserve<T>(yaml, useSourceGeneration);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_ChainOfMergeAliasesInBufferedNodes_IsBoundedByMaxDepth(bool useSourceGeneration)
    {
        Assert.Equal("a", Read(10)!["last"].Child!.Child!.Child!.Name);
        var exception = Assert.Throws<YamlException>(() => Read(5_000));
        Assert.Contains("maximum nesting depth of 64", exception.Message, StringComparison.Ordinal);

        Dictionary<string, MergePolymorphicBase>? Read(int count)
        {
            var yaml = "x0: &a0 {$type: node, Name: a}\n"
                + string.Concat(Enumerable.Range(1, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"x{i}: &a{i} {{$type: node, Name: a, Child: {{$type: node, <<: *a{i - 1}}}}}\n")))
                + string.Create(CultureInfo.InvariantCulture, $"last: {{$type: node, <<: *a{count}}}\n");
            return DeserializeWithPreserve<Dictionary<string, MergePolymorphicBase>>(yaml, useSourceGeneration);
        }
    }

    private static T? DeserializeWithPreserve<T>(string yaml, bool useSourceGeneration, int maxAliasExpansionNodeCount = 0)
        => useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, MergeKeyYamlContext.Default.CreateOptions(o => o with { ReferenceHandling = YamlReferenceHandling.Preserve, MaxAliasExpansionNodeCount = maxAliasExpansionNodeCount }))
            : YamlSerializer.Deserialize<T>(yaml, PreserveOptions with { MaxAliasExpansionNodeCount = maxAliasExpansionNodeCount });

    private static YamlSerializerOptions PreserveOptions => new() { ReferenceHandling = YamlReferenceHandling.Preserve };

    private static T? Deserialize<T>(string yaml, bool useSourceGeneration)
        => useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, MergeKeyYamlContext.Default)
            : YamlSerializer.Deserialize<T>(yaml);

    internal sealed class MergePayload
    {
        public int A { get; set; }

        public int B { get; set; }
    }

    private sealed class Config
    {
        public Section? Defaults { get; set; }

        public Section? Prod { get; set; }
    }

    private sealed class Section
    {
        public int Timeout { get; set; }

        public int Retries { get; set; }

        public string? Name { get; set; }
    }

    private sealed class RecordConfig
    {
        public SectionRecord? Defaults { get; set; }

        public SectionRecord? Prod { get; set; }
    }

    private sealed record SectionRecord(int Timeout, int Retries);

    internal sealed record MergeRecord(int B, int A = 0);

    internal sealed class MergeInitOnlyPayload
    {
        public int A { get; init; }

        public required int B { get; init; }
    }

    private sealed class PopulateConfig
    {
        public Section? Defaults { get; set; }

        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public Section Prod { get; } = new() { Name = "initial" };
    }

    internal sealed class MergeExtensible
    {
        [YamlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }

    internal sealed class MergeOverrides
    {
        public object? A { get; set; }
    }

    [YamlPolymorphic]
    [YamlDerivedType(typeof(MergePolymorphicNode), "node")]
    internal abstract class MergePolymorphicBase
    {
        public string? Name { get; set; }

        public MergePolymorphicBase? Child { get; set; }
    }

    internal sealed class MergePolymorphicNode : MergePolymorphicBase;

    internal sealed class MergeAliasRoot
    {
        public MergePayload? Defaults { get; set; }

        public MergePayload? Other { get; set; }

        public MergePayload? Prod { get; set; }

        public MergeRecord? Record { get; set; }

        public MergeInitOnlyPayload? InitOnly { get; set; }

        public Dictionary<string, int>? Map { get; set; }

        public Dictionary<string, object?>? Untyped { get; set; }

        public object? Any { get; set; }
    }

    internal sealed class MergeDictionaryHolder
    {
        public Dictionary<string, string>? Values { get; set; }
    }

    private sealed class DictionaryDefaultsConfig
    {
        public Dictionary<string, int>? Defaults { get; set; }

        public Section? Prod { get; set; }
    }

    [Fact]
    public void Deserialize_Object_ShouldApplyMergeSequenceInOrder()
    {
        var yaml =
            "<<:\n" +
            "  - { A: 1 }\n" +
            "  - { A: 2, B: 3 }\n";

        var result = YamlSerializer.Deserialize<MergePayload>(yaml);

        Assert.NotNull(result);
        Assert.Equal(1, result.A);
        Assert.Equal(3, result.B);
    }

    [Theory]
    [InlineData(false, "<<: [{ A: 1 }, { A: 3, B: 4 }]\n")]
    [InlineData(false, "<<: [{ <<: { A: 1 } }, { A: 3, B: 4 }]\n")]
    [InlineData(true, "<<: [{ A: 1 }, { A: 3, B: 4 }]\n")]
    [InlineData(true, "<<: [{ <<: { A: 1 } }, { A: 3, B: 4 }]\n")]
    public void Deserialize_Object_EarlierMergeSequenceMappingsTakePrecedence(bool useSourceGeneration, string yaml)
    {
        var payload = Deserialize<MergePayload>(yaml, useSourceGeneration);
        var record = Deserialize<MergeRecord>(yaml, useSourceGeneration);
        var initOnly = Deserialize<MergeInitOnlyPayload>(yaml, useSourceGeneration);

        Assert.NotNull(payload);
        Assert.Equal(1, payload.A);
        Assert.Equal(4, payload.B);
        Assert.NotNull(record);
        Assert.Equal(1, record.A);
        Assert.Equal(4, record.B);
        Assert.NotNull(initOnly);
        Assert.Equal(1, initOnly.A);
        Assert.Equal(4, initOnly.B);
    }

    [Fact]
    public void Deserialize_UntypedObject_ShouldApplyMergeSequenceInOrder()
    {
        var yaml =
            "<<:\n" +
            "  - { a: 1 }\n" +
            "  - { a: 2, b: 3 }\n";

        var result = YamlSerializer.Deserialize<Dictionary<string, object?>>(yaml);

        Assert.NotNull(result);
        Assert.Equal(1L, result["a"]);
        Assert.Equal(3L, result["b"]);
    }

    [Fact]
    public void Deserialize_Dictionary_ShouldApplyMergeAliasSequenceInOrder()
    {
        var yaml =
            "first: &f { a: 1 }\n" +
            "second: &s { a: 2, b: 3 }\n" +
            "merged:\n" +
            "  <<: [*f, *s]\n";

        var result = YamlSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(yaml, PreserveOptions);

        Assert.NotNull(result);
        Assert.Equal(1, result["merged"]["a"]);
        Assert.Equal(3, result["merged"]["b"]);
    }

    [Fact]
    public void Deserialize_Dictionary_ExplicitKeyWinsOverMergeWhateverItsPosition()
    {
        var before = YamlSerializer.Deserialize<Dictionary<string, int>>("a: 5\n<<: { a: 1 }\n");
        var after = YamlSerializer.Deserialize<Dictionary<string, int>>("<<: { a: 1 }\na: 5\n");

        Assert.NotNull(before);
        Assert.NotNull(after);
        Assert.Equal(5, before["a"]);
        Assert.Equal(5, after["a"]);
    }

    [Theory]
    [InlineData(YamlDuplicateKeyHandling.Error)]
    [InlineData(YamlDuplicateKeyHandling.FirstWins)]
    [InlineData(YamlDuplicateKeyHandling.LastWins)]
    public void Deserialize_ExplicitKeysBeforeAndBetweenMergeKeysWin(YamlDuplicateKeyHandling duplicateKeyHandling)
    {
        var options = new YamlSerializerOptions { DuplicateKeyHandling = duplicateKeyHandling };
        const string Yaml = "A: 5\n<<: { A: 1 }\nB: 6\n<<: { A: 2, B: 3 }\n";

        var payload = YamlSerializer.Deserialize<MergePayload>(Yaml, options);
        var record = YamlSerializer.Deserialize<MergeRecord>(Yaml, options);
        var dictionary = YamlSerializer.Deserialize<Dictionary<string, int>>(Yaml, options);
        var untyped = YamlSerializer.Deserialize<Dictionary<string, object?>>(Yaml, options);

        Assert.NotNull(payload);
        Assert.Equal((5, 6), (payload.A, payload.B));
        Assert.NotNull(record);
        Assert.Equal((5, 6), (record.A, record.B));
        Assert.NotNull(dictionary);
        Assert.Equal((5, 6), (dictionary["A"], dictionary["B"]));
        Assert.NotNull(untyped);
        Assert.HasCount(2, untyped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_ExplicitKeysBeforeAndBetweenMergeKeysWin_WithEitherSerializer(bool useSourceGeneration)
    {
        const string Yaml = "A: 5\n<<: { A: 1 }\nB: 6\n<<: { A: 2, B: 3 }\n";

        var payload = Deserialize<MergePayload>(Yaml, useSourceGeneration);
        var record = Deserialize<MergeRecord>(Yaml, useSourceGeneration);
        var dictionary = Deserialize<Dictionary<string, string>>(Yaml, useSourceGeneration);
        var holder = Deserialize<MergeDictionaryHolder>("Values:\n  A: x\n  <<: { A: y }\n  B: z\n  <<: { A: v, B: w, C: u }\n", useSourceGeneration);

        Assert.NotNull(payload);
        Assert.Equal((5, 6), (payload.A, payload.B));
        Assert.NotNull(record);
        Assert.Equal((5, 6), (record.A, record.B));
        Assert.NotNull(dictionary);
        Assert.Equal(("5", "6"), (dictionary["A"], dictionary["B"]));
        Assert.NotNull(holder?.Values);
        Assert.Equal(("x", "z", "u"), (holder.Values["A"], holder.Values["B"], holder.Values["C"]));
    }

    [Theory]
    [InlineData(false, "'<<': hello\n")]
    [InlineData(false, "\"<<\": hello\n")]
    [InlineData(false, "!!str << : hello\n")]
    [InlineData(true, "'<<': hello\n")]
    [InlineData(true, "\"<<\": hello\n")]
    [InlineData(true, "!!str << : hello\n")]
    public void Deserialize_Dictionary_QuotedOrTaggedMergeKeyIsAnOrdinaryKey(bool useSourceGeneration, string yaml)
    {
        var result = Deserialize<Dictionary<string, string>>(yaml, useSourceGeneration);

        Assert.NotNull(result);
        Assert.Equal("hello", result["<<"]);
    }

    [Theory]
    [InlineData(false, "'<<': hello\n")]
    [InlineData(false, "\"<<\": hello\n")]
    [InlineData(true, "'<<': hello\n")]
    [InlineData(true, "\"<<\": hello\n")]
    public void Deserialize_UntypedObject_QuotedMergeKeyIsAnOrdinaryKey(bool useSourceGeneration, string yaml)
    {
        var result = Deserialize<Dictionary<string, object?>>(yaml, useSourceGeneration);

        Assert.NotNull(result);
        Assert.Equal("hello", result["<<"]);
    }

    [Theory]
    [InlineData(false, "'<<': { A: 1 }\nB: 2\n")]
    [InlineData(false, "\"<<\": { A: 1 }\nB: 2\n")]
    [InlineData(false, "!!str << : { A: 1 }\nB: 2\n")]
    [InlineData(false, "<<: { \"<<\": { A: 1 }, B: 2 }\n")]
    [InlineData(true, "'<<': { A: 1 }\nB: 2\n")]
    [InlineData(true, "\"<<\": { A: 1 }\nB: 2\n")]
    [InlineData(true, "!!str << : { A: 1 }\nB: 2\n")]
    [InlineData(true, "<<: { \"<<\": { A: 1 }, B: 2 }\n")]
    public void Deserialize_Object_QuotedOrTaggedMergeKeyIsAnOrdinaryKey(bool useSourceGeneration, string yaml)
    {
        var result = Deserialize<MergePayload>(yaml, useSourceGeneration);

        Assert.NotNull(result);
        Assert.Equal(0, result.A);
        Assert.Equal(2, result.B);
    }

    [Theory]
    [InlineData(false, "<<: { A: 1 }\nB: 2\n")]
    [InlineData(false, "!!merge << : { A: 1 }\nB: 2\n")]
    [InlineData(false, "<<: { <<: { A: 1 }, B: 2 }\n")]
    [InlineData(true, "<<: { A: 1 }\nB: 2\n")]
    [InlineData(true, "!!merge << : { A: 1 }\nB: 2\n")]
    [InlineData(true, "<<: { <<: { A: 1 }, B: 2 }\n")]
    public void Deserialize_Object_PlainOrMergeTaggedMergeKeyIsApplied(bool useSourceGeneration, string yaml)
    {
        var result = Deserialize<MergePayload>(yaml, useSourceGeneration);

        Assert.NotNull(result);
        Assert.Equal(1, result.A);
        Assert.Equal(2, result.B);
    }

    [Theory]
    [InlineData(false, "\"<<\": { A: 1 }\nB: 2\n", 0)]
    [InlineData(false, "<<: { '<<': { A: 1 }, B: 2 }\n", 0)]
    [InlineData(false, "<<: { A: 1 }\nB: 2\n", 1)]
    [InlineData(true, "\"<<\": { A: 1 }\nB: 2\n", 0)]
    [InlineData(true, "<<: { '<<': { A: 1 }, B: 2 }\n", 0)]
    [InlineData(true, "<<: { A: 1 }\nB: 2\n", 1)]
    public void Deserialize_ObjectWithConstructor_OnlyPlainMergeKeyIsApplied(bool useSourceGeneration, string yaml, int expectedA)
    {
        var result = Deserialize<MergeRecord>(yaml, useSourceGeneration);

        Assert.NotNull(result);
        Assert.Equal(expectedA, result.A);
        Assert.Equal(2, result.B);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_DictionaryMember_QuotedMergeKeyIsAnOrdinaryKey(bool useSourceGeneration)
    {
        var result = Deserialize<MergeDictionaryHolder>("Values:\n  \"<<\": hello\n  other: world\n", useSourceGeneration);

        Assert.NotNull(result?.Values);
        Assert.Equal("hello", result.Values["<<"]);
        Assert.Equal("world", result.Values["other"]);
    }

    [Fact]
    public void Serialize_Dictionary_WithMergeKeyName_RoundTrips()
    {
        var value = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["<<"] = "hello",
            ["other"] = "world",
        };

        var yaml = YamlSerializer.Serialize(value);
        var roundTrip = YamlSerializer.Deserialize<Dictionary<string, string>>(yaml);

        Assert.NotNull(roundTrip);
        Assert.Equal("hello", roundTrip["<<"]);
        Assert.Equal("world", roundTrip["other"]);
    }
}

[YamlSerializable(typeof(YamlMergeKeyTests.MergePayload))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeRecord))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeInitOnlyPayload))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeDictionaryHolder))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeAliasRoot))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeExtensible))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeOverrides))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeKeyTests.MergePayload>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeKeyTests.MergeInitOnlyPayload>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeKeyTests.MergePolymorphicBase>))]
[YamlSerializable(typeof(Dictionary<string, int>))]
[YamlSerializable(typeof(Dictionary<string, Dictionary<int, int>>))]
[YamlSerializable(typeof(Dictionary<string, Dictionary<string, object?>>))]
[YamlSerializable(typeof(Dictionary<string, Dictionary<string, int>>))]
[YamlSerializable(typeof(Dictionary<string, string>))]
[YamlSerializable(typeof(Dictionary<string, object?>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeKeyTests.UnsharedUntypedDictionary>))]
[YamlSerializable(typeof(Dictionary<string, OrderedDictionary<string, object?>>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeKeyTests.MergeMembers>))]
[YamlSerializable(typeof(Dictionary<string, YamlMergeKeyTests.MergeMembersRecord>))]
[YamlSerializable(typeof(Dictionary<string, Dictionary<string, string?>>))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeBufferedRoot<Dictionary<string, string?>>))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeBufferedRoot<Dictionary<string, object?>>))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeBufferedRoot<YamlMergeKeyTests.MergeNamed>))]
[YamlSerializable(typeof(YamlMergeKeyTests.MergeBufferedRoot<YamlMergeKeyTests.UnsharedDictionary>))]
internal sealed partial class MergeKeyYamlContext : YamlSerializerContext
{
    public MergeKeyYamlContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
