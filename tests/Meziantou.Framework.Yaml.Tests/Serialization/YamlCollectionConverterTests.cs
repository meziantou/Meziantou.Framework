using System.Collections.Concurrent;
using System.Collections.Frozen;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlCollectionConverterTests
{
    private sealed class EnumerableModel
    {
        public IEnumerable<int> Values { get; set; } = Array.Empty<int>();
    }

    // A Collection<T> is filled through its list, while a type that derives from it gets its items through InsertItem
    [Fact]
    public void Collection_RoundTripAndDerivedCollectionsGetTheirItems()
    {
        var collection = YamlSerializer.Deserialize<System.Collections.ObjectModel.Collection<int>>("[1, 2, 3]");
        var counting = YamlSerializer.Deserialize<CountingCollection>("[1, 2, 3]");
        var observable = YamlSerializer.Deserialize<System.Collections.ObjectModel.ObservableCollection<int>>("[1, 2, 3]");

        Assert.Equal([1, 2, 3], collection!);
        Assert.Equal([1, 2, 3], counting!);
        Assert.Equal(3, counting!.InsertCount);
        Assert.Equal([1, 2, 3], observable!);
        Assert.Equal("- 1\n- 2\n- 3\n", YamlSerializer.Serialize(collection));
        Assert.Equal("- 1\n- 2\n- 3\n", YamlSerializer.Serialize(counting));
    }

    private sealed class CountingCollection : System.Collections.ObjectModel.Collection<int>
    {
        public int InsertCount { get; private set; }

        protected override void InsertItem(int index, int item)
        {
            InsertCount++;
            base.InsertItem(index, item);
        }
    }

    [Fact]
    public void Array_RoundTrip()
    {
        var data = new[] { 1, 2, 3 };
        var yaml = YamlSerializer.Serialize(data);
        var roundTrip = YamlSerializer.Deserialize<int[]>(yaml);

        Assert.NotNull(roundTrip);
        Assert.Equal(data, roundTrip);
    }

    [Fact]
    public void IEnumerable_RoundTripThroughObjectProperty()
    {
        var model = new EnumerableModel { Values = new[] { 1, 2, 3 } };
        var yaml = YamlSerializer.Serialize(model);

        var deserialized = YamlSerializer.Deserialize<EnumerableModel>(yaml);
        Assert.NotNull(deserialized);

        var values = deserialized.Values.ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, values);
    }

    [Fact]
    public void DictionaryKeyPolicy_AppliesToSerializedKeys()
    {
        var options = new YamlSerializerOptions { DictionaryKeyPolicy = YamlNamingPolicy.CamelCase };
        var yaml = YamlSerializer.Serialize(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["MyKey"] = 1,
                ["OtherKey"] = 2,
            },
            options);

        Assert.Contains("myKey: 1", yaml);
        Assert.Contains("otherKey: 2", yaml);
        Assert.DoesNotContain("MyKey:", yaml);
        Assert.DoesNotContain("OtherKey:", yaml);
    }

    [Fact]
    public void DictionaryKeyPolicy_PascalCase_AppliesToSerializedKeys()
    {
        var options = new YamlSerializerOptions { DictionaryKeyPolicy = YamlNamingPolicy.PascalCase };
        var yaml = YamlSerializer.Serialize(
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["myKey"] = 1,
                ["OtherKey"] = 2,
            },
            options);

        Assert.Contains("MyKey: 1", yaml);
        Assert.Contains("OtherKey: 2", yaml);
        Assert.DoesNotContain("myKey:", yaml);
    }

    [Fact]
    public void Indentation_RespectsIndentSize()
    {
        var yaml = YamlSerializer.Serialize(
            new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal)
            {
                ["outer"] = new Dictionary<string, int>(StringComparer.Ordinal) { ["inner"] = 1 },
            },
            new YamlSerializerOptions { IndentSize = 4 });

        Assert.Contains("outer:\n    inner: 1\n", yaml);
    }

    [Fact]
    public void MultiDimensionalArray_IsNotSupported()
    {
        var value = Array.CreateInstance(typeof(int), 1, 2);
        var exception = Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(value, value.GetType()));

        Assert.Contains("Multi-dimensional", exception.Message);
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Deserialize("- - 1\n", value.GetType()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinkedList_RoundTrip(bool useSourceGeneration)
    {
        var model = new CollectionConverterModel { Linked = new LinkedList<int>([1, 2]) };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConverterModel>(yaml, useSourceGeneration);
        var root = Deserialize<LinkedList<int>>("- 3\n- 4\n", useSourceGeneration);

        Assert.Contains("Linked:\n  - 1\n  - 2\n", yaml);
        Assert.Equal(new[] { 1, 2 }, roundTrip!.Linked!);
        Assert.Equal(new[] { 3, 4 }, root!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MutableDictionaryTypes_RoundTripAsMappings(bool useSourceGeneration)
    {
        var model = new CollectionConverterModel
        {
            Sorted = new SortedDictionary<string, int>(StringComparer.Ordinal) { ["b"] = 2, ["a"] = 1 },
            Concurrent = new ConcurrentDictionary<string, int>(StringComparer.Ordinal) { ["c"] = 3 },
            SortedByNumber = new SortedDictionary<int, string> { [2] = "two", [1] = "one" },
            Derived = new DerivedStringDictionary { ["d"] = 4 },
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConverterModel>(yaml, useSourceGeneration)!;
        var root = Deserialize<SortedDictionary<string, int>>("z: 26\n<<: {y: 25}\n", useSourceGeneration)!;

        Assert.Contains("Sorted:\n  a: 1\n  b: 2\n", yaml);
        Assert.Contains("Concurrent:\n  c: 3\n", yaml);
        Assert.Contains("SortedByNumber:\n  1: one\n  2: two\n", yaml);
        Assert.Contains("Derived:\n  d: 4\n", yaml);
        Assert.Equal(model.Sorted, roundTrip.Sorted!);
        Assert.Equal(3, roundTrip.Concurrent!["c"]);
        Assert.Equal(model.SortedByNumber, roundTrip.SortedByNumber!);
        Assert.Equal(4, roundTrip.Derived!["d"]);
        Assert.Equal(new Dictionary<string, int>(StringComparer.Ordinal) { ["y"] = 25, ["z"] = 26 }, root);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StringKeyedDictionaryInterfaces_ReadLikeDictionary(bool useSourceGeneration)
    {
        const string Yaml = "null: 1\n<<: {merged: 2}\n";

        var dictionary = Deserialize<IDictionary<string, int>>(Yaml, useSourceGeneration)!;
        var readOnlyDictionary = Deserialize<IReadOnlyDictionary<string, int>>(Yaml, useSourceGeneration)!;
        var caseInsensitive = Deserialize<IDictionary<string, int>>("Key: 1\n", useSourceGeneration, static options => options with { PropertyNameCaseInsensitive = true })!;

        Assert.Equal(1, dictionary["null"]);
        Assert.Equal(2, dictionary["merged"]);
        Assert.Equal(1, readOnlyDictionary["null"]);
        Assert.Equal(2, readOnlyDictionary["merged"]);
        Assert.Equal(1, caseInsensitive["key"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MergeSequence_EarlierMappingsTakePrecedence(bool useSourceGeneration)
    {
        const string Yaml = "<<: [{a: 1}, {a: 3, b: 4}]\n";

        var root = Deserialize<Dictionary<string, int>>(Yaml, useSourceGeneration)!;
        var member = Deserialize<CollectionConverterModel>("Sorted:\n  <<: [{a: 1}, {a: 3, b: 4}]\n", useSourceGeneration)!;

        Assert.Equal(1, root["a"]);
        Assert.Equal(4, root["b"]);
        Assert.Equal(1, member.Sorted!["a"]);
        Assert.Equal(4, member.Sorted["b"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DuplicateKeys_AreDetectedWhenTheSchemaDisablesMergeKeys(bool useSourceGeneration)
    {
        static YamlSerializerOptions Json(YamlSerializerOptions options) => options with { Schema = YamlSchemaKind.Json };

        Assert.Throws<YamlException>(() => Deserialize<Dictionary<string, int>>("a: 1\na: 2\n", useSourceGeneration, Json));
        Assert.Throws<YamlException>(() => Deserialize<CollectionConverterModel>("Sorted:\n  a: 1\n  a: 2\n", useSourceGeneration, Json));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DateOnlyAndTimeOnlyKeys_UseRoundTripFormat(bool useSourceGeneration)
    {
        var model = new CollectionConverterModel
        {
            DateKeys = new Dictionary<DateOnly, int> { [new DateOnly(2024, 1, 2)] = 1 },
            TimeKeys = new Dictionary<TimeOnly, int> { [new TimeOnly(3, 4, 5, 6)] = 2 },
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConverterModel>(yaml, useSourceGeneration)!;

        Assert.Contains("DateKeys:\n  2024-01-02: 1\n", yaml);
        Assert.Contains("TimeKeys:\n  03:04:05.0060000: 2\n", yaml);
        Assert.Equal(model.DateKeys, roundTrip.DateKeys!);
        Assert.Equal(model.TimeKeys, roundTrip.TimeKeys!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullKeyOfReferenceType_Throws(bool useSourceGeneration)
    {
        var exception = Assert.Throws<YamlException>(() => Deserialize<Dictionary<Uri, int>>("~: 1\n", useSourceGeneration));

        Assert.Contains("Dictionary key cannot be null.", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HalfElements_ReadSpecialValues(bool useSourceGeneration)
    {
        var values = Deserialize<List<Half>>("- .inf\n- -.inf\n- .nan\n- 1_0\n", useSourceGeneration)!;
        var model = Deserialize<CollectionConverterModel>("Ratio: .inf\n", useSourceGeneration)!;

        Assert.Equal(Half.PositiveInfinity, values[0]);
        Assert.Equal(Half.NegativeInfinity, values[1]);
        Assert.True(Half.IsNaN(values[2]));
        Assert.Equal((Half)10, values[3]);
        Assert.Equal(Half.PositiveInfinity, model.Ratio);
        Assert.Equal("- .inf\n- -.inf\n", Serialize(new List<Half> { Half.PositiveInfinity, Half.NegativeInfinity }, useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ElementsAndKeys_HonorUseSchema(bool useSourceGeneration)
    {
        static YamlSerializerOptions Json(YamlSerializerOptions options) => options with { UseSchema = true, Schema = YamlSchemaKind.Json };
        static YamlSerializerOptions Core(YamlSerializerOptions options) => options with { UseSchema = true, Schema = YamlSchemaKind.Core };

        Assert.Throws<YamlException>(() => Deserialize<List<int>>("- '1'\n", useSourceGeneration, Core));
        Assert.Throws<YamlException>(() => Deserialize<List<int>>("- 0x2A\n", useSourceGeneration, Json));
        Assert.Throws<YamlException>(() => Deserialize<List<int>>("- !!float 1\n", useSourceGeneration, Json));
        Assert.Throws<YamlException>(() => Deserialize<Dictionary<int, int>>("'1': 1\n", useSourceGeneration, Core));
        Assert.Equal(new[] { 42 }, Deserialize<List<int>>("- 0x2A\n", useSourceGeneration, Core)!);
        Assert.Equal(new[] { 42d }, Deserialize<List<double>>("- 0x2A\n", useSourceGeneration, Core)!);
    }

    [Theory]
    [InlineData("Error")]
    [InlineData("FirstWins")]
    [InlineData("LastWins")]
    public void KeyValuePair_HonorsTheOptionsOfTheContext(string handling)
    {
        YamlSerializerContext context = handling switch
        {
            "Error" => DuplicateErrorPairYamlContext.Default,
            "FirstWins" => FirstWinsPairYamlContext.Default,
            _ => LastWinsPairYamlContext.Default,
        };

        const string Duplicate = "Key: alpha\nKey: beta\nValue: 1\n";
        if (handling is "Error")
        {
            Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<KeyValuePair<string, int>>(Duplicate, context));
            Assert.Equal(new("a", 0), YamlSerializer.Deserialize<KeyValuePair<string, int>>("Key: a\nTypo: 1\n", context));
        }
        else
        {
            Assert.Equal(new(handling is "FirstWins" ? "alpha" : "beta", 1), YamlSerializer.Deserialize<KeyValuePair<string, int>>(Duplicate, context));
            Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<KeyValuePair<string, int>>("Key: a\nTypo: 1\n", context));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YamlNodeMember_NullAssignsNull(bool useSourceGeneration)
    {
        var model = Deserialize<CollectionConverterModel>("Mapping: null\nSequence: ~\n", useSourceGeneration)!;

        Assert.Null(model.Mapping);
        Assert.Null(model.Sequence);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YamlSequenceRoot_KeepsTheNodeModel(bool useSourceGeneration)
    {
        var sequence = Deserialize<YamlSequence>("&items !!seq\n- 'a'\n", useSourceGeneration)!;

        Assert.Equal("items", sequence.Anchor);
        Assert.Equal("tag:yaml.org,2002:seq", sequence.Tag);
        Assert.Throws<YamlException>(() => Deserialize<YamlSequence>("~\n", useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void YamlNode_RoundTripKeepsScalarStylesAndTags(bool useSourceGeneration)
    {
        const string Yaml = "'null': '1'\nplain: null\ntagged: !!str 2\n";

        var node = Deserialize<YamlNode>(Yaml, useSourceGeneration);
        var yaml = Serialize(node, useSourceGeneration);
        var values = Deserialize<Dictionary<string, object>>(yaml, useSourceGeneration)!;

        Assert.Equal(Yaml, yaml, ignoreLineEndingDifferences: true);
        Assert.Equal("1", values["null"]);
        Assert.Null(values["plain"]);
        Assert.Equal("2", values["tagged"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructedCollections_RoundTripAsSequences(bool useSourceGeneration)
    {
        var model = new CollectionConverterModel
        {
            Queue = new Queue<int>([1, 2]),
            Stack = new Stack<string>(["bottom", "top"]),
            ConcurrentQueue = new ConcurrentQueue<int>([3, 4]),
            ConcurrentStack = new ConcurrentStack<int>([5, 6]),
            ConcurrentBag = new ConcurrentBag<int>([7]),
            Segment = new ArraySegment<int>([0, 8, 9, 0], 1, 2),
            FrozenSet = new[] { "a" }.ToFrozenSet(StringComparer.Ordinal),
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConverterModel>(yaml, useSourceGeneration)!;

        Assert.Contains("Queue:\n  - 1\n  - 2\n", yaml);
        Assert.Contains("Stack:\n  - top\n  - bottom\n", yaml);
        Assert.Contains("ConcurrentQueue:\n  - 3\n  - 4\n", yaml);
        Assert.Contains("ConcurrentStack:\n  - 6\n  - 5\n", yaml);
        Assert.Contains("ConcurrentBag:\n  - 7\n", yaml);
        Assert.Contains("Segment:\n  - 8\n  - 9\n", yaml);
        Assert.Contains("FrozenSet:\n  - a\n", yaml);
        Assert.Equal(new[] { 1, 2 }, roundTrip.Queue!);
        Assert.Equal(new[] { "top", "bottom" }, roundTrip.Stack!);
        Assert.Equal(new[] { 3, 4 }, roundTrip.ConcurrentQueue!);
        Assert.Equal(new[] { 6, 5 }, roundTrip.ConcurrentStack!);
        Assert.Equal(new[] { 7 }, roundTrip.ConcurrentBag!);
        Assert.Equal(new[] { 8, 9 }, roundTrip.Segment);
        Assert.Equal(new[] { "a" }, roundTrip.FrozenSet!);
        Assert.Null(Deserialize<CollectionConverterModel>("Queue: null\n", useSourceGeneration)!.Queue);
        Assert.Equal(yaml, Serialize(roundTrip, useSourceGeneration));

        Assert.Equal("- c\n- b\n- a\n", Serialize(new Stack<string>(["a", "b", "c"]), useSourceGeneration));
        Assert.Equal(new[] { "c", "b", "a" }, Deserialize<Stack<string>>("- c\n- b\n- a\n", useSourceGeneration)!);
        Assert.Equal("null\n", Serialize(default(ArraySegment<int>), useSourceGeneration));
        Assert.Null(Deserialize<ArraySegment<int>>("null\n", useSourceGeneration).Array);
        Assert.Equal(new[] { 1, 2 }, Deserialize<Queue<int>>("[1, 2]\n", useSourceGeneration)!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenDictionary_RoundTripsAsMapping(bool useSourceGeneration)
    {
        var model = new CollectionConverterModel
        {
            FrozenDictionary = new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 }.ToFrozenDictionary(StringComparer.Ordinal),
            FrozenNumberDictionary = new Dictionary<int, string> { [2] = "two" }.ToFrozenDictionary(),
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConverterModel>(yaml, useSourceGeneration)!;
        var root = Deserialize<FrozenDictionary<string, int>>("Key: 1\n<<: {other: 2}\n", useSourceGeneration, static options => options with { PropertyNameCaseInsensitive = true })!;

        Assert.Contains("FrozenDictionary:\n  a: 1\nFrozenNumberDictionary:\n  2: two\n", yaml);
        Assert.Equal(1, roundTrip.FrozenDictionary!["a"]);
        Assert.Equal("two", roundTrip.FrozenNumberDictionary![2]);
        Assert.Equal(1, root["key"]);
        Assert.Equal(2, root["other"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pairs_RejectANullScalar(bool useSourceGeneration)
    {
        foreach (var yaml in new[] { "~", "null", "" })
        {
            Assert.Throws<YamlException>(() => Deserialize<KeyValuePair<string, int>>("--- " + yaml + "\n", useSourceGeneration));
            Assert.Throws<YamlException>(() => Deserialize<System.Numerics.Complex>("--- " + yaml + "\n", useSourceGeneration));
        }

        Assert.Throws<YamlException>(() => Deserialize<CollectionConverterModel>("Pairs: [~]\n", useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeyValuePair_HonorsTheDuplicateAndUnmappedKeyPolicies(bool useSourceGeneration)
    {
        const string Duplicate = "Key: alpha\nValue: 1\nValue: 2\nKey: beta\n";
        const string Unknown = "Key: alpha\nValue: 1\nTypo: 2\n";
        static YamlSerializerOptions FirstWins(YamlSerializerOptions options) => options with { DuplicateKeyHandling = YamlDuplicateKeyHandling.FirstWins };
        static YamlSerializerOptions LastWins(YamlSerializerOptions options) => options with { DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins };
        static YamlSerializerOptions CaseInsensitive(YamlSerializerOptions options) => options with { PropertyNameCaseInsensitive = true };
        static YamlSerializerOptions Strict(YamlSerializerOptions options) => options with { UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow };

        Assert.Throws<YamlException>(() => Deserialize<KeyValuePair<string, int>>(Duplicate, useSourceGeneration));
        Assert.Throws<YamlException>(() => Deserialize<CollectionConverterModel>("Pairs: [{Key: 1, Key: 2}]\n", useSourceGeneration));
        Assert.Throws<YamlException>(() => Deserialize<KeyValuePair<string, int>>("Key: a\nextra: 1\nextra: 2\n", useSourceGeneration));
        Assert.Equal(new("alpha", 1), Deserialize<KeyValuePair<string, int>>(Duplicate, useSourceGeneration, FirstWins));
        Assert.Equal(new("alpha", 1), Deserialize<KeyValuePair<string, int>>("Key: alpha\nValue: 1\nValue: [not a number]\n", useSourceGeneration, FirstWins));
        Assert.Equal(new("beta", 2), Deserialize<KeyValuePair<string, int>>(Duplicate, useSourceGeneration, LastWins));

        Assert.Throws<YamlException>(() => Deserialize<KeyValuePair<string, int>>("Key: a\nkey: b\n", useSourceGeneration, CaseInsensitive));
        Assert.Equal(new("a", 0), Deserialize<KeyValuePair<string, int>>("Key: a\nkey: b\n", useSourceGeneration));

        Assert.Equal(new("alpha", 1), Deserialize<KeyValuePair<string, int>>(Unknown, useSourceGeneration));
        var exception = Assert.Throws<YamlException>(() => Deserialize<KeyValuePair<string, int>>(Unknown, useSourceGeneration, Strict));
        Assert.Contains("Typo", exception.Message);
        Assert.Equal(new("alpha", 1), Deserialize<KeyValuePair<string, int>>("Key: alpha\nValue: 1\n", useSourceGeneration, Strict));

        // A nested pair, whose keys are not the ones of its parent
        Assert.Equal([new(1, "a"), new(1, "a")], Deserialize<CollectionConverterModel>("Pairs: [{Key: 1, Value: a}, {Key: 1, Value: a}]\n", useSourceGeneration)!.Pairs!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Complex_HonorsTheDuplicateKeyPolicyAndSkipsTheUnknownKeys(bool useSourceGeneration)
    {
        const string Duplicate = "{Real: 1, Imaginary: 2, Real: 3}";
        const string Unknown = "{Real: 1, Imaginary: 2, Magnitude: 3}";

        Assert.Throws<YamlException>(() => Deserialize<System.Numerics.Complex>(Duplicate, useSourceGeneration));
        Assert.Equal(new(1, 2), Deserialize<System.Numerics.Complex>(Duplicate, useSourceGeneration, static options => options with { DuplicateKeyHandling = YamlDuplicateKeyHandling.FirstWins }));
        Assert.Equal(new(3, 2), Deserialize<System.Numerics.Complex>(Duplicate, useSourceGeneration, static options => options with { DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins }));
        Assert.Equal(new(1, 2), Deserialize<System.Numerics.Complex>(Unknown, useSourceGeneration));
        Assert.Equal(new(1, 2), Deserialize<System.Numerics.Complex>(Unknown, useSourceGeneration, static options => options with { UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeyValuePair_RoundTripsAsKeyAndValueMapping(bool useSourceGeneration)
    {
        var model = new CollectionConverterModel
        {
            Pair = new KeyValuePair<string, int>("a", 1),
            Pairs = [new KeyValuePair<int, string?>(2, "b"), new KeyValuePair<int, string?>(3, null)],
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConverterModel>(yaml, useSourceGeneration)!;
        var camelCase = Serialize(new KeyValuePair<string, int>("c", 4), useSourceGeneration, static options => options with { PropertyNamingPolicy = YamlNamingPolicy.CamelCase });

        Assert.Contains("Pair:\n  Key: a\n  Value: 1\nPairs:\n  - Key: 2\n    Value: b\n  - Key: 3\n    Value: null\n", yaml);
        Assert.Equal(model.Pair, roundTrip.Pair);
        Assert.Equal(model.Pairs, roundTrip.Pairs!);
        Assert.Equal("key: c\nvalue: 4\n", camelCase);
        Assert.Equal(new KeyValuePair<string, int>("d", 5), Deserialize<KeyValuePair<string, int>>("value: 5\nextra: [1]\nKEY: d\n", useSourceGeneration, static options => options with { PropertyNameCaseInsensitive = true }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Complex_RoundTripsAsRealAndImaginaryMapping(bool useSourceGeneration)
    {
        var model = new ComplexModel
        {
            Value = new System.Numerics.Complex(1.5, -2),
            Optional = new System.Numerics.Complex(double.NaN, double.PositiveInfinity),
            Values = [new(1, 2), new(3, 4)],
#if NET11_0_OR_GREATER
            Double = new System.Numerics.Complex<double>(0.5, 0.25),
            Half = new System.Numerics.Complex<Half>((Half)1, Half.NegativeInfinity),
            Decimal = new System.Numerics.Complex<System.Numerics.Decimal64>(System.Numerics.Decimal64.Parse("1.50", CultureInfo.InvariantCulture), System.Numerics.Decimal64.NaN),
            OptionalDecimal = null,
#endif
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<ComplexModel>(yaml, useSourceGeneration)!;

        Assert.Equal("""
            Value:
              Real: 1.5
              Imaginary: -2.0
            Optional:
              Real: .nan
              Imaginary: .inf
            Values:
              - Real: 1.0
                Imaginary: 2.0
              - Real: 3.0
                Imaginary: 4.0

            """
#if NET11_0_OR_GREATER
            .TrimEnd('\n') + """

            Double:
              Real: 0.5
              Imaginary: 0.25
            Half:
              Real: 1.0
              Imaginary: -.inf
            Decimal:
              Real: 1.50
              Imaginary: .nan
            OptionalDecimal: null

            """
#endif
            , yaml, ignoreLineEndingDifferences: true);
        Assert.Equal(model.Value, roundTrip.Value);
        Assert.True(double.IsNaN(roundTrip.Optional!.Value.Real));
        Assert.Equal(double.PositiveInfinity, roundTrip.Optional.Value.Imaginary);
        Assert.Equal(model.Values, roundTrip.Values!);
#if NET11_0_OR_GREATER
        Assert.Equal(model.Double, roundTrip.Double);
        Assert.Equal(model.Half, roundTrip.Half);
        Assert.Equal("1.50", roundTrip.Decimal.Real.ToString(CultureInfo.InvariantCulture));
        Assert.True(System.Numerics.Decimal64.IsNaN(roundTrip.Decimal.Imaginary));
        Assert.Null(roundTrip.OptionalDecimal);
#endif

        // The names follow the naming policy; a missing part is zero, and an unknown entry (such as the Magnitude and the
        // Phase that the object converter wrote) is skipped
        var camelCase = Serialize(new System.Numerics.Complex(3, 4), useSourceGeneration, options => options with { PropertyNamingPolicy = YamlNamingPolicy.CamelCase });
        Assert.Equal("real: 3.0\nimaginary: 4.0\n", camelCase, ignoreLineEndingDifferences: true);
        Assert.Equal(new System.Numerics.Complex(3, 4), Deserialize<System.Numerics.Complex>("Real: 3\nImaginary: 4\nMagnitude: 5\nPhase: 0.93\n", useSourceGeneration));
        Assert.Equal(new System.Numerics.Complex(0, 2), Deserialize<System.Numerics.Complex>("IMAGINARY: 2\n", useSourceGeneration, options => options with { PropertyNameCaseInsensitive = true }));
        Assert.Throws<YamlException>(() => Deserialize<System.Numerics.Complex>("1.5\n", useSourceGeneration));
        Assert.Throws<YamlException>(() => Deserialize<System.Numerics.Complex>("Real: abc\n", useSourceGeneration));
    }

    [Fact]
    public void Complex_UsesTheConverterOfThePartsOfEachOptions()
    {
        var value = new System.Numerics.Complex(1.5, -2);
        var customOptions = new YamlSerializerOptions { Converters = [new PrefixedDoubleConverter()] };

        // The converter of Complex is shared, so the converter of its parts must come from the options of each call
        Assert.Equal("Real: 1.5\nImaginary: -2.0\n", YamlSerializer.Serialize(value), ignoreLineEndingDifferences: true);
        Assert.Equal("Real: x1.5\nImaginary: x-2\n", YamlSerializer.Serialize(value, customOptions), ignoreLineEndingDifferences: true);
        Assert.Equal("Real: 1.5\nImaginary: -2.0\n", YamlSerializer.Serialize(value), ignoreLineEndingDifferences: true);
        Assert.Equal(value, YamlSerializer.Deserialize<System.Numerics.Complex>("Real: x1.5\nImaginary: x-2\n", customOptions));
    }

    private sealed class PrefixedDoubleConverter : YamlConverter<double>
    {
        public override double Read(YamlReader reader)
        {
            var scalar = reader.GetScalarValue();
            reader.Read();
            return double.Parse(scalar.AsSpan(1), CultureInfo.InvariantCulture);
        }

        public override void Write(YamlWriter writer, double value)
        {
            writer.WriteScalar("x" + value.ToString(CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectKeyedDictionary_KeepsTheTypeOfItsKeys(bool useSourceGeneration)
    {
        var value = new Dictionary<object, object>
        {
            ["text"] = 1,
            ["2"] = "string key",
            [2] = "number key",
            ["null"] = "null text",
            [true] = "boolean key",
        };

        var yaml = Serialize(value, useSourceGeneration);
        var roundTrip = Deserialize<Dictionary<object, object>>(yaml, useSourceGeneration)!;

        Assert.Equal("text: 1\n\"2\": string key\n2: number key\n\"null\": null text\ntrue: boolean key\n", yaml);
        Assert.Equal("string key", roundTrip["2"]);
        // An untyped integer is read as a long, like an integer value of an object member.
        Assert.Equal("number key", roundTrip[2L]);
        Assert.Equal("null text", roundTrip["null"]);
        Assert.Equal("boolean key", roundTrip[true]);
        Assert.Throws<YamlException>(() => Deserialize<Dictionary<object, object>>("~: 1\n", useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullLikeDictionaryKeys_AreQuoted(bool useSourceGeneration)
    {
        var yaml = Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { ["null"] = 1, ["~"] = 2, ["NULL"] = 3, ["1"] = 4 }, useSourceGeneration);
        var uriYaml = Serialize(new Dictionary<Uri, int> { [new Uri("null", UriKind.Relative)] = 1, [new Uri("~", UriKind.Relative)] = 2 }, useSourceGeneration);

        Assert.Equal("\"null\": 1\n\"~\": 2\n\"NULL\": 3\n1: 4\n", yaml);
        Assert.Equal("\"null\": 1\n\"~\": 2\n", uriYaml);
        Assert.Equal(2, Deserialize<Dictionary<Uri, int>>(uriYaml, useSourceGeneration)![new Uri("~", UriKind.Relative)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ObjectRoot_RoundTrips(bool useSourceGeneration)
    {
        object value = new Dictionary<string, object> { ["a"] = 1 };

        var yaml = useSourceGeneration
            ? YamlSerializer.Serialize(value, CollectionConverterYamlContext.Default.Object)
            : YamlSerializer.Serialize(value, typeof(object));
        var roundTrip = useSourceGeneration
            ? YamlSerializer.Deserialize(yaml, CollectionConverterYamlContext.Default.Object)
            : YamlSerializer.Deserialize<object>(yaml);

        Assert.Equal("a: 1\n", yaml);
        Assert.Equal(1, Assert.IsType<Dictionary<object, object?>>(roundTrip)["a"]);
        Assert.Equal(yaml, Serialize<object>(value, useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectionConstructorParameters_AreRead(bool useSourceGeneration)
    {
        var value = new CollectionConstructorRecord(
            new Dictionary<string, int>(StringComparer.Ordinal) { ["a"] = 1 },
            [2, 3],
            [4],
            ["x"],
            new Queue<int>([5]));

        var yaml = Serialize(value, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConstructorRecord>(yaml, useSourceGeneration)!;

        Assert.Equal("Map:\n  a: 1\nItems:\n  - 2\n  - 3\nArray:\n  - 4\nNames:\n  - x\nQueue:\n  - 5\n", yaml);
        Assert.Equal(1, roundTrip.Map["a"]);
        Assert.Equal(new[] { 2, 3 }, roundTrip.Items);
        Assert.Equal(new[] { 4 }, roundTrip.Array);
        Assert.Equal(new[] { "x" }, roundTrip.Names);
        Assert.Equal(new[] { 5 }, roundTrip.Queue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectionInterfaceElements_RoundTrip(bool useSourceGeneration)
    {
        var model = new CollectionConverterModel
        {
            Nested = [[1, 2], [3]],
            NestedMap = new Dictionary<string, IReadOnlyList<int>>(StringComparer.Ordinal) { ["a"] = [4] },
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<CollectionConverterModel>(yaml, useSourceGeneration)!;
        var root = Deserialize<List<IEnumerable<int>>>("- [1]\n- []\n", useSourceGeneration)!;

        Assert.Contains("Nested:\n  -\n    - 1\n    - 2\n  -\n    - 3\nNestedMap:\n  a:\n    - 4\n", yaml);
        Assert.Equal(new[] { 1, 2 }, roundTrip.Nested![0]);
        Assert.Equal(new[] { 3 }, roundTrip.Nested[1]);
        Assert.Equal(new[] { 4 }, roundTrip.NestedMap!["a"]);
        Assert.Equal(new[] { 1 }, root[0]);
        Assert.Empty(root[1]);
    }

    [Fact]
    public void CustomReadOnlyCollection_Example()
    {
        #region YamlSerializer_CustomCollection
        // internal sealed class CustomList(IEnumerable<int> values) : IReadOnlyList<int>
        var yaml = YamlSerializer.Serialize(new CustomList([1, 2]));
        Assert.Equal("- 1\n- 2\n", yaml);

        var list = YamlSerializer.Deserialize<CustomList>(yaml);
        Assert.Equal([1, 2], list!);
        #endregion
    }

    private static YamlSerializerOptions GetCustomCollectionOptions(bool useSourceGeneration, YamlReferenceHandling referenceHandling = YamlReferenceHandling.None)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = referenceHandling };
        return useSourceGeneration ? new CustomCollectionYamlContext(options).Options : options;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustomReadOnlyCollections_RoundTrip(bool useSourceGeneration)
    {
        var options = GetCustomCollectionOptions(useSourceGeneration);
        var model = new CustomCollectionModel
        {
            List = new CustomList([1, 2]),
            Struct = new CustomStructList([3]),
            NullableStruct = new CustomStructList([4]),
            Dictionary = new CustomDictionary<string, CustomList>(new Dictionary<string, CustomList>(StringComparer.Ordinal) { ["a"] = new CustomList([5]) }),
            IntDictionary = new CustomDictionary<int, string>(new Dictionary<int, string> { [1] = "b" }),
        };

        var yaml = YamlSerializer.Serialize(model, options);
        Assert.Equal("""
            List:
              - 1
              - 2
            Struct:
              - 3
            NullableStruct:
              - 4
            Dictionary:
              a:
                - 5
            IntDictionary:
              1: b
            Missing: null

            """, yaml, ignoreLineEndingDifferences: true);

        var result = YamlSerializer.Deserialize<CustomCollectionModel>(yaml, options)!;
        Assert.Equal([1, 2], result.List!);
        Assert.Equal([3], result.Struct);
        Assert.Equal([4], result.NullableStruct!.Value);
        Assert.Equal([5], result.Dictionary!["a"]);
        Assert.Equal("b", result.IntDictionary![1]);
        Assert.Null(result.Missing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustomReadOnlyCollection_WithPreservedReferences_KeepsTheInstance(bool useSourceGeneration)
    {
        var options = GetCustomCollectionOptions(useSourceGeneration, YamlReferenceHandling.Preserve);
        var list = new CustomList([1]);
        var lists = YamlSerializer.Deserialize<List<CustomList>>(YamlSerializer.Serialize(new List<CustomList> { list, list }, options), options)!;
        Assert.Equal([1], lists[0]);
        Assert.Same(lists[0], lists[1]);

        var model = YamlSerializer.Deserialize<CustomCollectionModel>("Dictionary: {a: &a [1], b: *a}\nList: *a\n", options)!;
        Assert.Same(model.List!, model.Dictionary!["b"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustomReadOnlyCollection_WithoutConstructor_IsOnlyWritten(bool useSourceGeneration)
    {
        var options = GetCustomCollectionOptions(useSourceGeneration);
        Assert.Equal("- a\n- b\n", YamlSerializer.Serialize(new WriteOnlySequence(), options), ignoreLineEndingDifferences: true);
        Assert.Contains("no public constructor", Assert.Throws<NotSupportedException>(() => YamlSerializer.Deserialize<WriteOnlySequence>("- a\n", options)).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnumerableObject_WhoseMembersCanBeReadBack_IsWrittenAsAMapping(bool useSourceGeneration)
    {
        var options = GetCustomCollectionOptions(useSourceGeneration);
        Assert.Equal("Items:\n  - 1\nCount: 1\n", YamlSerializer.Serialize(new EnumerableWithSettableMember { Items = [1] }, options), ignoreLineEndingDifferences: true);
        Assert.Equal([1], YamlSerializer.Deserialize<EnumerableWithSettableMember>("Items: [1]", options)!);
        Assert.Equal("Items:\n  - 1\n", YamlSerializer.Serialize(new EnumerableWithMatchingConstructor([1]), options), ignoreLineEndingDifferences: true);
        Assert.Equal([1], YamlSerializer.Deserialize<EnumerableWithMatchingConstructor>("Items: [1]", options)!);
    }

    [Fact]
    public void Binary_Example()
    {
        #region YamlSerializer_Binary
        var bytes = YamlSerializer.Deserialize<byte[]>("!!binary AQID");

        Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        #endregion
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Binary_IsReadIntoAByteArray(bool useSourceGeneration)
    {
        foreach (var useSchema in new[] { false, true })
        {
            var options = new YamlSerializerOptions { UseSchema = useSchema };
            if (useSourceGeneration)
            {
                options = new CustomCollectionYamlContext(options).Options;
            }

            var model = YamlSerializer.Deserialize<CustomCollectionModel>("""
                Bytes: !!binary |
                  AQID
                  BAUG
                BytesList:
                  - !!binary "AQ=="
                  - [1, 2]
                  - !!binary null
                  - !!binary ''
                  - !!binary
                  - null
                """, options)!;
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, model.Bytes!);
            Assert.Equal([[1], [1, 2], [0x9E, 0xE9, 0x65], [], [], null], model.BytesList!);

            Assert.Empty(YamlSerializer.Deserialize<CustomCollectionModel>("Bytes: !!binary", options)!.Bytes!);
            Assert.Null(YamlSerializer.Deserialize<CustomCollectionModel>("Bytes: null", options)!.Bytes);
            Assert.Equal(new byte[] { 0x9E, 0xE9, 0x65 }, YamlSerializer.Deserialize<CustomCollectionModel>("Bytes: !!binary null", options)!.Bytes!);

            var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<CustomCollectionModel>("Bytes: !!binary A", options));
            Assert.Contains("Base64", exception.Message);
            Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<CustomCollectionModel>("Bytes: AQID", options));
            Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<CustomCollectionModel>("List: !!binary AQID", options));
        }
    }

    [Fact]
    public void UnsupportedTypes_ThrowNotSupportedException()
    {
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Deserialize<System.Collections.ArrayList>("- 1\n"));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(new System.Collections.Hashtable { ["a"] = 1 }));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(typeof(int)));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(1..5));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Deserialize<Range>("Start: {Value: 1}\n"));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize<Index?>(^1));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize<Func<int>>(() => 1));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(new UnsupportedCollectionModel()));
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Deserialize<IAsyncEnumerable<int>>("- 1\n"));
        Assert.Contains("is enumerable", Assert.ThrowsAny<Exception>(() => YamlSerializer.Serialize(new EnumerableWithoutMembers())).Message);
        Assert.Contains("is enumerable", Assert.ThrowsAny<Exception>(() => YamlSerializer.Deserialize<EnumerableWithoutMembers>("{}\n")).Message);

        Assert.Contains("is enumerable", Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(new EnumerableWithoutReadableMember())).Message);

        var keyException = Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(new Dictionary<CollectionConverterModel, int> { [new CollectionConverterModel()] = 1 }));
        Assert.Contains("Dictionary key type", keyException.Message);
        Assert.Throws<NotSupportedException>(() => YamlSerializer.Deserialize<Dictionary<CollectionConverterModel, int>>("a: 1\n"));
    }

    [Fact]
    public void DictionaryKey_WithConverterAttribute_IsWrittenByTheConverter()
    {
        var value = new Dictionary<ConverterKey, int>
        {
            [new ConverterKey("a")] = 1,
            [new ConverterKey("b: c")] = 2, // Needs quotes
            [new ConverterKey("42")] = 3, // Would be read as a number without quotes
        };

        var yaml = YamlSerializer.Serialize(value);
        Assert.Equal("key-a: 1\n\"key-b: c\": 2\nkey-42: 3\n", yaml);
        Assert.Equal(value, YamlSerializer.Deserialize<Dictionary<ConverterKey, int>>(yaml));
    }

    [Fact]
    public void DictionaryKey_WithConverterInOptions_IsWrittenByTheConverter()
    {
        var options = new YamlSerializerOptions { Converters = [new OptionsKeyConverter()] };
        var value = new Dictionary<OptionsKey, int> { [new OptionsKey(42)] = 1, [new OptionsKey(-1)] = 2 };

        var yaml = YamlSerializer.Serialize(value, options);
        Assert.Equal("\"42\": 1\n\"-1\": 2\n", yaml);
        Assert.Equal(value, YamlSerializer.Deserialize<Dictionary<OptionsKey, int>>(yaml, options));
    }

    [Fact]
    public void DictionaryKey_ConverterThatWritesAMapping_Throws()
    {
        var options = new YamlSerializerOptions { Converters = [new MappingKeyConverter()] };
        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Serialize(new Dictionary<OptionsKey, int> { [new OptionsKey(1)] = 1 }, options));
        Assert.Contains("must write a scalar", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullableScalarElements_RoundTrip(bool useSourceGeneration)
    {
        var guid = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var date = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var model = new NullableElementCollectionModel
        {
            Ints = [1, null],
            IntArray = [1, null],
            IntMap = new Dictionary<string, int?>(StringComparer.Ordinal) { ["a"] = 1, ["b"] = null },
            Guids = [guid, null],
            Kinds = [NullableElementKind.Second, null],
            Dates = [date, null],
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<NullableElementCollectionModel>(yaml, useSourceGeneration)!;

        Assert.Equal(
            "Ints:\n  - 1\n  - null\n" +
            "IntArray:\n  - 1\n  - null\n" +
            "IntMap:\n  a: 1\n  b: null\n" +
            "Guids:\n  - 11111111-1111-1111-1111-111111111111\n  - null\n" +
            "Kinds:\n  - Second\n  - null\n" +
            "Dates:\n  - 2024-01-02T03:04:05.0000000Z\n  - null\n",
            yaml);
        Assert.Equal(model.Ints, roundTrip.Ints!);
        Assert.Equal(model.IntArray, roundTrip.IntArray!);
        Assert.Equal(model.IntMap, roundTrip.IntMap!);
        Assert.Equal(model.Guids, roundTrip.Guids!);
        Assert.Equal(model.Kinds, roundTrip.Kinds!);
        Assert.Equal(model.Dates, roundTrip.Dates!);
        Assert.Equal("- 1\n- null\n", Serialize(new List<int?> { 1, null }, useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JsonSchema_WritesEveryScalarThatIsNotANullBooleanOrNumberQuoted(bool useSourceGeneration)
    {
        static YamlSerializerOptions Json(YamlSerializerOptions options) => options with { UseSchema = true, Schema = YamlSchemaKind.Json };
        var model = CreateScalarFormattingModel();

        var yaml = Serialize(model, useSourceGeneration, Json);
        var roundTrip = Deserialize<ScalarFormattingModel>(yaml, useSourceGeneration, Json)!;

        Assert.Equal(
            "\"Name\": \"text\"\n" +
            "\"Count\": 1\n" +
            "\"Double\": 1.0\n" +
            "\"Single\": 2.0\n" +
            "\"Half\": 3.0\n" +
            "\"Decimal\": 4\n" +
            "\"Infinity\": !!float .inf\n" +
            "\"Flag\": true\n" +
            "\"Nothing\": null\n" +
            "\"Kind\": \"Second\"\n" +
            "\"When\": \"2024-01-02\"\n" +
            "\"Id\": \"00000000-0000-0000-0000-000000000001\"\n" +
            "\"DoubleKeys\":\n" +
            "  1.0: \"one\"\n",
            yaml);
        Assert.Equal(model.Name, roundTrip.Name);
        Assert.Equal(model.Kind, roundTrip.Kind);
        Assert.Equal(model.When, roundTrip.When);
        Assert.Equal(model.Id, roundTrip.Id);
        Assert.Equal(double.PositiveInfinity, roundTrip.Infinity);
        Assert.Equal("one", roundTrip.DoubleKeys![1.0]);
    }

    [Theory]
    [InlineData(false, "Name: text\n")]
    [InlineData(false, "\"Name\": text\n")]
    [InlineData(false, "Name: \"text\"\n")]
    [InlineData(false, "\"Nothing\": ~\n")]
    [InlineData(false, "\"Flag\": True\n")]
    [InlineData(false, "\"Nothing\":\n")]
    [InlineData(false, "\"Count\": 0x1\n")]
    [InlineData(true, "Name: text\n")]
    [InlineData(true, "\"Name\": text\n")]
    [InlineData(true, "\"Nothing\": ~\n")]
    [InlineData(true, "\"Flag\": True\n")]
    public void JsonSchema_RejectsPlainScalarsThatAreNotANullBooleanOrNumber(bool useSourceGeneration, string yaml)
    {
        static YamlSerializerOptions Json(YamlSerializerOptions options) => options with { UseSchema = true, Schema = YamlSchemaKind.Json };

        Assert.Throws<YamlException>(() => Deserialize<ScalarFormattingModel>(yaml, useSourceGeneration, Json));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JsonSchema_AcceptsQuotedStringsAndTaggedPlainScalars(bool useSourceGeneration)
    {
        static YamlSerializerOptions Json(YamlSerializerOptions options) => options with { UseSchema = true, Schema = YamlSchemaKind.Json };

        var model = Deserialize<ScalarFormattingModel>("\"Name\": !!str text\n\"Count\": 2\n\"Flag\": true\n\"Nothing\": null\n\"Kind\": 'Second'\n", useSourceGeneration, Json)!;

        Assert.Equal("text", model.Name);
        Assert.Equal(2, model.Count);
        Assert.True(model.Flag);
        Assert.Null(model.Nothing);
        Assert.Equal(NullableElementKind.Second, model.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WholeFloatingPointNumbers_AreWrittenAsFloats(bool useSourceGeneration)
    {
        var yaml = Serialize(CreateScalarFormattingModel(), useSourceGeneration);

        Assert.Contains("Double: 1.0\nSingle: 2.0\nHalf: 3.0\nDecimal: 4\n", yaml);
        Assert.Contains("DoubleKeys:\n  1.0: one\n", yaml);
        Assert.Equal("- 10000000000000000.0\n- 1E+300\n- -0.0\n- 0.5\n", Serialize(new List<double> { 1e16, 1e300, -0.0, 0.5 }, useSourceGeneration));

        var untyped = Assert.IsType<Dictionary<object, object?>>(YamlSerializer.Deserialize<object>(yaml));
        Assert.Equal(1.0, untyped["Double"]);
        Assert.Equal(2.0, untyped["Single"]);
        Assert.Equal(3.0, untyped["Half"]);
        Assert.Equal("one", Assert.IsType<Dictionary<object, object?>>(untyped["DoubleKeys"])[1.0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreferPlainStyleDisabled_QuotesStrings(bool useSourceGeneration)
    {
        static YamlSerializerOptions Quoted(YamlSerializerOptions options) => options with { ScalarStylePreferences = new YamlScalarStylePreferences { PreferPlainStyle = false } };
        var model = new ScalarFormattingModel { Name = "text", Count = 1, Flag = true, Kind = NullableElementKind.Second };

        var yaml = Serialize(model, useSourceGeneration, Quoted);

        Assert.StartsWith("\"Name\": \"text\"\n\"Count\": 1\n\"Double\": 0.0\n", yaml);
        Assert.Contains("\"Flag\": true\n\"Nothing\": null\n\"Kind\": Second\n", yaml);
        Assert.Equal("text", Deserialize<ScalarFormattingModel>(yaml, useSourceGeneration)!.Name);
    }

    [Fact]
    public void PreferPlainStyleDisabled_KeepsTheTypeOfNonStringKeys()
    {
        var options = new YamlSerializerOptions { WriteIndented = false, ScalarStylePreferences = new YamlScalarStylePreferences { PreferPlainStyle = false } };
        var value = new Dictionary<object, object?> { [9L] = null, [true] = 1L, [1.5] = "a", ["2"] = "b", ["c"] = "d" };

        var yaml = YamlSerializer.Serialize<object>(value, options);

        Assert.Equal("{9: null, true: 1, 1.5: \"a\", \"2\": \"b\", \"c\": \"d\"}\n", yaml);
        var roundTrip = Assert.IsType<Dictionary<object, object?>>(YamlSerializer.Deserialize<object>(yaml, options));
        Assert.Null(roundTrip[9L]);
        Assert.Equal(1L, roundTrip[true]);
        Assert.Equal("a", roundTrip[1.5]);
        Assert.Equal("b", roundTrip["2"]);
        Assert.Equal("d", roundTrip["c"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JsonSchema_NonFiniteFloatKeysAreTagged(bool useSchema)
    {
        var options = new YamlSerializerOptions { Schema = YamlSchemaKind.Json, UseSchema = useSchema };
        var value = new Dictionary<object, object?> { [double.NegativeInfinity] = "a", [double.NaN] = "b", [1.5] = "c" };

        var yaml = YamlSerializer.Serialize<object>(value, options);

        Assert.Equal("!!float -.inf: \"a\"\n!!float .nan: \"b\"\n1.5: \"c\"\n", yaml);
        var roundTrip = Assert.IsType<Dictionary<object, object?>>(YamlSerializer.Deserialize<object>(yaml, options));
        Assert.Equal("a", roundTrip[double.NegativeInfinity]);
        Assert.Equal("b", roundTrip[double.NaN]);
        Assert.Equal("c", roundTrip[1.5]);
    }

    [Fact]
    public void PreferPlainStyleDisabled_IsHonoredFromTheSourceGenerationOptions()
    {
        var yaml = YamlSerializer.Serialize(new ScalarFormattingModel { Name = "text" }, QuotedStringsYamlContext.Default);

        Assert.StartsWith("\"Name\": \"text\"\n", yaml);
    }

    [Fact]
    public void PreferPlainStyleDisabled_DoesNotOverrideAnExplicitStringStyle()
    {
        var options = new YamlSerializerOptions { ScalarStylePreferences = new YamlScalarStylePreferences { PreferPlainStyle = false, StringStyle = ScalarStyle.Plain } };

        Assert.Equal("text\n", YamlSerializer.Serialize("text", options));
    }

    private static ScalarFormattingModel CreateScalarFormattingModel() => new()
    {
        Name = "text",
        Count = 1,
        Double = 1.0,
        Single = 2f,
        Half = (Half)3,
        Decimal = 4m,
        Infinity = double.PositiveInfinity,
        Flag = true,
        Kind = NullableElementKind.Second,
        When = new DateOnly(2024, 1, 2),
        Id = new Guid("00000000-0000-0000-0000-000000000001"),
        DoubleKeys = new Dictionary<double, string> { [1.0] = "one" },
    };

    private static string Serialize<T>(T value, bool useSourceGeneration, Func<YamlSerializerOptions, YamlSerializerOptions>? configure = null)
    {
        configure ??= static options => options;
        return useSourceGeneration
            ? YamlSerializer.Serialize(value, CollectionConverterYamlContext.Default.CreateOptions(configure))
            : YamlSerializer.Serialize(value, configure(new YamlSerializerOptions()));
    }

    private static T? Deserialize<T>(string yaml, bool useSourceGeneration, Func<YamlSerializerOptions, YamlSerializerOptions>? configure = null)
    {
        configure ??= static options => options;
        return useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, CollectionConverterYamlContext.Default.CreateOptions(configure))
            : YamlSerializer.Deserialize<T>(yaml, configure(new YamlSerializerOptions()));
    }
}

#pragma warning disable MA0048 // File name must match type name
internal sealed class DerivedStringDictionary : Dictionary<string, int>
{
}

internal sealed class ComplexModel
{
    public System.Numerics.Complex Value { get; set; }

    public System.Numerics.Complex? Optional { get; set; }

    public List<System.Numerics.Complex>? Values { get; set; }
#if NET11_0_OR_GREATER

    public System.Numerics.Complex<double> Double { get; set; }

    public System.Numerics.Complex<Half> Half { get; set; }

    public System.Numerics.Complex<System.Numerics.Decimal64> Decimal { get; set; }

    public System.Numerics.Complex<System.Numerics.Decimal128>? OptionalDecimal { get; set; }
#endif
}

internal sealed class CollectionConverterModel
{
    public LinkedList<int>? Linked { get; set; }

    public SortedDictionary<string, int>? Sorted { get; set; }

    public ConcurrentDictionary<string, int>? Concurrent { get; set; }

    public SortedDictionary<int, string>? SortedByNumber { get; set; }

    public DerivedStringDictionary? Derived { get; set; }

    public Dictionary<DateOnly, int>? DateKeys { get; set; }

    public Dictionary<TimeOnly, int>? TimeKeys { get; set; }

    public Half Ratio { get; set; }

    public YamlMapping? Mapping { get; set; }

    public YamlSequence? Sequence { get; set; }

    public Queue<int>? Queue { get; set; }

    public Stack<string>? Stack { get; set; }

    public ConcurrentQueue<int>? ConcurrentQueue { get; set; }

    public ConcurrentStack<int>? ConcurrentStack { get; set; }

    public ConcurrentBag<int>? ConcurrentBag { get; set; }

    public ArraySegment<int> Segment { get; set; }

    public FrozenSet<string>? FrozenSet { get; set; }

    public FrozenDictionary<string, int>? FrozenDictionary { get; set; }

    public FrozenDictionary<int, string>? FrozenNumberDictionary { get; set; }

    public KeyValuePair<string, int> Pair { get; set; }

    public List<KeyValuePair<int, string?>>? Pairs { get; set; }

    public List<IEnumerable<int>>? Nested { get; set; }

    public Dictionary<string, IReadOnlyList<int>>? NestedMap { get; set; }
}

internal enum NullableElementKind
{
    First,
    Second,
}

internal sealed class NullableElementCollectionModel
{
    public List<int?>? Ints { get; set; }

    public int?[]? IntArray { get; set; }

    public Dictionary<string, int?>? IntMap { get; set; }

    public List<Guid?>? Guids { get; set; }

    public List<NullableElementKind?>? Kinds { get; set; }

    public List<DateTime?>? Dates { get; set; }
}

internal sealed class ScalarFormattingModel
{
    public string? Name { get; set; }

    public int Count { get; set; }

    public double Double { get; set; }

    public float Single { get; set; }

    public Half Half { get; set; }

    public decimal Decimal { get; set; }

    public double Infinity { get; set; }

    public bool Flag { get; set; }

    public string? Nothing { get; set; }

    public NullableElementKind Kind { get; set; }

    public DateOnly When { get; set; }

    public Guid Id { get; set; }

    public Dictionary<double, string>? DoubleKeys { get; set; }
}

internal sealed record CollectionConstructorRecord(Dictionary<string, int> Map, List<int> Items, int[] Array, IReadOnlyList<string> Names, Queue<int> Queue);

internal readonly struct EnumerableWithoutMembers : System.Collections.IEnumerable
{
    public System.Collections.IEnumerator GetEnumerator() => Enumerable.Range(1, 2).GetEnumerator();
}

internal sealed class EnumerableWithoutReadableMember : System.Collections.IEnumerable
{
    public int Count { get; } = 2;

    public System.Collections.IEnumerator GetEnumerator() => Enumerable.Range(1, 2).GetEnumerator();
}

internal sealed class CustomList(IEnumerable<int> values) : IReadOnlyList<int>
{
    private readonly int[] _values = [.. values];

    public int this[int index] => _values[index];

    public int Count => _values.Length;

    public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)_values).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal readonly struct CustomStructList(int[] values) : IEnumerable<int>
{
    public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)(values ?? [])).GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class CustomDictionary<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> values) : IReadOnlyDictionary<TKey, TValue>
    where TKey : notnull
{
    public TValue this[TKey key] => values[key];

    public IEnumerable<TKey> Keys => values.Keys;

    public IEnumerable<TValue> Values => values.Values;

    public int Count => values.Count;

    public bool ContainsKey(TKey key) => values.ContainsKey(key);

    public bool TryGetValue(TKey key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TValue value) => values.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => values.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class WriteOnlySequence : IEnumerable<string>
{
    public int Extra { get; } = 1;

    IEnumerator<string> IEnumerable<string>.GetEnumerator() => ((IEnumerable<string>)["a", "b"]).GetEnumerator();

    // The type can be enumerated with a pattern that does not give the elements
    public System.Collections.IEnumerator GetEnumerator() => throw new NotSupportedException();
}

internal sealed class EnumerableWithSettableMember : IEnumerable<int>
{
    public List<int> Items { get; set; } = [];

    public int Count => Items.Count;

    public IEnumerator<int> GetEnumerator() => Items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class EnumerableWithMatchingConstructor(IReadOnlyList<int> items) : IEnumerable<int>
{
    public IReadOnlyList<int> Items { get; } = items;

    public IEnumerator<int> GetEnumerator() => Items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class CustomCollectionModel
{
    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
    public byte[]? Bytes { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
    public List<byte[]?>? BytesList { get; set; }

    public CustomList? List { get; set; }

    public CustomStructList Struct { get; set; }

    public CustomStructList? NullableStruct { get; set; }

    public CustomDictionary<string, CustomList>? Dictionary { get; set; }

    public CustomDictionary<int, string>? IntDictionary { get; set; }

    public CustomList? Missing { get; set; }
}

[YamlSerializable(typeof(CustomCollectionModel))]
[YamlSerializable(typeof(WriteOnlySequence))]
[YamlSerializable(typeof(EnumerableWithSettableMember))]
[YamlSerializable(typeof(EnumerableWithMatchingConstructor))]
[YamlSerializable(typeof(List<CustomList>))]
internal sealed partial class CustomCollectionYamlContext : YamlSerializerContext
{
    public CustomCollectionYamlContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}

internal sealed class UnsupportedCollectionModel
{
    public System.Collections.ArrayList? Items { get; set; } = [];
}

[YamlSerializable(typeof(CollectionConverterModel))]
[YamlSerializable(typeof(LinkedList<int>))]
[YamlSerializable(typeof(SortedDictionary<string, int>))]
[YamlSerializable(typeof(IDictionary<string, int>))]
[YamlSerializable(typeof(IReadOnlyDictionary<string, int>))]
[YamlSerializable(typeof(Dictionary<Uri, int>))]
[YamlSerializable(typeof(Dictionary<int, int>))]
[YamlSerializable(typeof(Dictionary<string, int>))]
[YamlSerializable(typeof(List<Half>))]
[YamlSerializable(typeof(List<int>))]
[YamlSerializable(typeof(List<double>))]
[YamlSerializable(typeof(YamlSequence))]
[YamlSerializable(typeof(YamlNode))]
[YamlSerializable(typeof(Dictionary<string, object>))]
[YamlSerializable(typeof(Dictionary<object, object>))]
[YamlSerializable(typeof(object))]
[YamlSerializable(typeof(Stack<string>))]
[YamlSerializable(typeof(Queue<int>))]
[YamlSerializable(typeof(ArraySegment<int>))]
[YamlSerializable(typeof(FrozenDictionary<string, int>))]
[YamlSerializable(typeof(KeyValuePair<string, int>))]
[YamlSerializable(typeof(ComplexModel))]
[YamlSerializable(typeof(System.Numerics.Complex))]
[YamlSerializable(typeof(CollectionConstructorRecord))]
[YamlSerializable(typeof(List<IEnumerable<int>>))]
[YamlSerializable(typeof(NullableElementCollectionModel))]
[YamlSerializable(typeof(List<int?>))]
[YamlSerializable(typeof(ScalarFormattingModel))]
internal sealed partial class CollectionConverterYamlContext : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(PreferPlainStyle = false)]
[YamlSerializable(typeof(ScalarFormattingModel))]
internal sealed partial class QuotedStringsYamlContext : YamlSerializerContext
{
}

[YamlConverter(typeof(ConverterKeyConverter))]
internal readonly record struct ConverterKey(string Value);

internal sealed class ConverterKeyConverter : YamlConverter<ConverterKey>
{
    public override ConverterKey Read(YamlReader reader)
    {
        var value = reader.GetScalarValue();
        reader.Read();
        return new ConverterKey(value["key-".Length..]);
    }

    public override void Write(YamlWriter writer, ConverterKey value) => writer.WriteString("key-" + value.Value);
}

internal readonly record struct OptionsKey(int Value);

// Writes the number as a string, so the key is quoted
internal sealed class OptionsKeyConverter : YamlConverter<OptionsKey>
{
    public override OptionsKey Read(YamlReader reader)
    {
        var value = int.Parse(reader.GetScalarValue(), CultureInfo.InvariantCulture);
        reader.Read();
        return new OptionsKey(value);
    }

    public override void Write(YamlWriter writer, OptionsKey value) => writer.WriteString(value.Value.ToString(CultureInfo.InvariantCulture));
}

internal sealed class MappingKeyConverter : YamlConverter<OptionsKey>
{
    public override OptionsKey Read(YamlReader reader) => throw new NotSupportedException();

    public override void Write(YamlWriter writer, OptionsKey value)
    {
        writer.WriteStartMapping();
        writer.WritePropertyName("Value");
        writer.WriteScalar(value.Value);
        writer.WriteEndMapping();
    }
}

[YamlSourceGenerationOptions(DuplicateKeyHandling = YamlDuplicateKeyHandling.Error, UnmappedMemberHandling = YamlUnmappedMemberHandling.Skip)]
[YamlSerializable(typeof(KeyValuePair<string, int>))]
internal sealed partial class DuplicateErrorPairYamlContext : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(DuplicateKeyHandling = YamlDuplicateKeyHandling.FirstWins, UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow)]
[YamlSerializable(typeof(KeyValuePair<string, int>))]
internal sealed partial class FirstWinsPairYamlContext : YamlSerializerContext
{
}

[YamlSourceGenerationOptions(DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins, UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow)]
[YamlSerializable(typeof(KeyValuePair<string, int>))]
internal sealed partial class LastWinsPairYamlContext : YamlSerializerContext
{
}
