using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Nodes;
using YamlStream = Meziantou.Framework.Yaml.Nodes.YamlStream;

namespace Meziantou.Framework.Yaml.Tests;

public class YamlNodeTest
{
    private static YamlMapping CreateIndexedMapping()
    {
        var mapping = new YamlMapping();
        for (var i = 0; i < 9; i++)
        {
            mapping["key" + i] = new YamlValue(i);
        }

        Assert.True(mapping.ContainsKey("key0"));
        return mapping;
    }

    [Fact]
    public void Mapping_PairRemovalAndIndexOf_CompareTheKeyAndTheValue()
    {
        var key = new YamlValue("key");
        var nullKey = new YamlValue("null");
        var value = new YamlValue("first");
        var mapping = new YamlMapping { { key, value }, { nullKey, null } };
        var collection = (ICollection<KeyValuePair<YamlNode, YamlNode?>>)mapping;

        foreach (var wrong in (YamlNode?[])[new YamlValue("second"), null])
        {
            Assert.DoesNotContain(new KeyValuePair<YamlNode, YamlNode?>(key, wrong), collection);
            Assert.Equal(-1, mapping.IndexOf(new(key, wrong)));
            Assert.False(collection.Remove(new(key, wrong)));
        }

        Assert.Equal(-1, mapping.IndexOf(new(nullKey, value)));
        Assert.False(collection.Remove(new(nullKey, value)));
        Assert.HasCount(2, mapping);

        Assert.Equal(0, mapping.IndexOf(new(key, value)));
        Assert.Equal(1, mapping.IndexOf(new(nullKey, null)));
        Assert.True(collection.Remove(new(nullKey, null)));
        Assert.True(collection.Remove(new(key, value)));
        Assert.Empty(mapping);
    }

    [Fact]
    public void Value_DatesAndTimes_KeepTheirPrecision()
    {
        var date = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
        Assert.Equal("2024-01-02T03:04:05.1234567Z", new YamlValue(date).Value);
        foreach (var kind in (DateTimeKind[])[DateTimeKind.Utc, DateTimeKind.Unspecified])
        {
            var copy = new YamlValue(DateTime.SpecifyKind(date, kind)).ToObject<DateTime>();
            Assert.Equal(date.Ticks, copy.Ticks);
            Assert.Equal(kind, copy.Kind);
        }

        var offset = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromMinutes(-150)).AddTicks(1234567);
        Assert.Equal("2024-01-02T03:04:05.1234567-02:30", new YamlValue(offset).Value);
        var offsetCopy = new YamlValue(offset).ToObject<DateTimeOffset>();
        Assert.Equal(offset.Ticks, offsetCopy.Ticks);
        Assert.Equal(offset.Offset, offsetCopy.Offset);

        var time = new TimeOnly(3, 4, 5).Add(TimeSpan.FromTicks(1234567));
        Assert.Equal(time, new YamlValue(time).ToObject<TimeOnly>());
        Assert.Equal("2024-01-02", new YamlValue(new DateOnly(2024, 1, 2)).Value);
        Assert.Equal(new TimeSpan(1, 2, 3, 4, 5), new YamlValue(new TimeSpan(1, 2, 3, 4, 5)).ToObject<TimeSpan>());
    }

    [Fact]
    public void Mapping_StringLookups_SeeTheChangedTextOfAKey()
    {
        var mapping = CreateIndexedMapping();
        ((YamlValue)mapping[0].Key).Value = "renamed";

        Assert.True(mapping.ContainsKey("renamed"));
        Assert.False(mapping.ContainsKey("key0"));
        Assert.True(mapping.TryGetValue("renamed", out var value));
        Assert.Equal("0", ((YamlValue)value).Value);

        mapping["renamed"] = new YamlValue("updated");
        Assert.HasCount(9, mapping);

        ((YamlValue)mapping[0].Key).Scalar = new Scalar("again");
        Assert.False(mapping.Remove("renamed"));
        Assert.True(mapping.Remove("again"));
        Assert.HasCount(8, mapping);
    }

    [Fact]
    public void Mapping_StringLookups_SeeTheChangedTextOfAnAddedKey()
    {
        var mapping = CreateIndexedMapping();
        var key = new YamlValue("added");
        mapping.Add(key, new YamlValue(1));
        Assert.True(mapping.ContainsKey("added"));

        key.Value = "key0";
        Assert.False(mapping.ContainsKey("added"));
        Assert.Equal("0", ((YamlValue)mapping["key0"]!).Value);

        mapping.RemoveAt(0);
        Assert.Equal("1", ((YamlValue)mapping["key0"]!).Value);
    }

    [Fact]
    public void Mapping_StringLookups_SeeTheChangedTextOfAKeyOfTwoMappings()
    {
        var first = CreateIndexedMapping();
        var second = new YamlMapping();
        foreach (var entry in first)
        {
            second.Add(entry.Key, new YamlValue("second"));
        }

        Assert.True(second.ContainsKey("key0"));
        ((YamlValue)first[0].Key).Value = "renamed";

        foreach (var mapping in new[] { first, second })
        {
            Assert.True(mapping.ContainsKey("renamed"));
            Assert.False(mapping.ContainsKey("key0"));
            Assert.True(mapping.ContainsKey("key1"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Mapping_ChangesWithLookups_DoNotBuildTheIndexForEachChange(bool removesLast)
    {
        const int Count = 4_000;
        var mapping = new YamlMapping();
        for (var i = 0; i < Count; i++)
        {
            mapping.Add(new YamlValue("k" + i.ToString(CultureInfo.InvariantCulture)), new YamlValue(i));
        }

        var names = Enumerable.Range(0, Count).Select(i => "k" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        if (removesLast)
        {
            Array.Reverse(names);
        }

        // The index of the keys takes more than 100 KB: building it for each change would allocate hundreds of megabytes
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        foreach (var name in names)
        {
            Assert.True(mapping.Remove(name));
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Empty(mapping);
        Assert.InRange(allocated, 0, 50_000_000);
    }

    [Fact]
    public void Mapping_RenamedKeysWithLookups_DoNotBuildTheIndexForEachChange()
    {
        const int Count = 2_000;
        var mapping = new YamlMapping();
        for (var i = 0; i < Count; i++)
        {
            mapping.Add(new YamlValue("k" + i.ToString(CultureInfo.InvariantCulture)), new YamlValue(i));
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Count; i++)
        {
            ((YamlValue)mapping[i].Key).Value = "renamed" + i.ToString(CultureInfo.InvariantCulture);
            Assert.True(mapping.ContainsKey("renamed" + i.ToString(CultureInfo.InvariantCulture)));
            Assert.False(mapping.ContainsKey("k" + i.ToString(CultureInfo.InvariantCulture)));
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 30_000_000);
    }

    [Fact]
    public void EnumerateEvents_CanBeEnumeratedSeveralTimes()
    {
        var stream = YamlStream.Load(new StringReader("a: [1, {b: c}]\n"));
        foreach (var events in new[] { stream.EnumerateEvents(), stream[0].EnumerateEvents(), stream[0].Contents!.EnumerateEvents() })
        {
            var expected = events.ToList();
            Assert.NotEmpty(expected);
            Assert.Equal(expected, events.ToList());

            using var first = events.GetEnumerator();
            Assert.True(first.MoveNext());
            using var second = events.GetEnumerator();
            Assert.True(second.MoveNext());
            Assert.True(first.MoveNext());
            Assert.Same(expected[0], second.Current);
            Assert.Same(expected[1], first.Current);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void NodeThatContainsItself_IsReported(int kind)
    {
        var sequence = new YamlSequence();
        var mapping = new YamlMapping();
        YamlNode node = kind is 0 or 3 ? sequence : mapping;
        switch (kind)
        {
            case 0:
                sequence.Add(sequence);
                break;
            case 1:
                mapping.Add(new YamlValue("key"), mapping);
                break;
            case 2:
                mapping.Add(mapping, new YamlValue("value"));
                break;
            case 3:
                // Each level has two branches
                sequence.Add(sequence);
                sequence.Add(new YamlValue("a"));
                sequence.Add(sequence);
                break;
            case 4:
                mapping.Add(new YamlValue("key"), sequence);
                sequence.Add(mapping);
                break;
        }

        AssertReported(() => node.ToString());
        AssertReported(() => node.DeepClone());
        AssertReported(() => _ = node.EnumerateEvents().Count());
        AssertReported(() => node.WriteTo(new Emitter(TextWriter.Null)));
        Assert.Throws<YamlException>(() => YamlSerializer.Serialize(node));

        var document = new YamlStreamDocument { Contents = node };
        AssertReported(() => document.ToString());
        AssertReported(() => document.DeepClone());
        AssertReported(() => _ = new YamlStream { document }.EnumerateEvents().Count());

        var stream = YamlStream.Load(new StringReader("a: [1]\nb: 2\n"));
        ((YamlMapping)stream[0].Contents!)["b"] = node;
        AssertReported(() => stream.ToString());
        AssertReported(() => stream.ToStringPreservingFormatting());

        static void AssertReported(Action action) => Assert.Contains("contains itself", Assert.Throws<YamlException>(action).Message);
    }

    // The check of the cycles visits every node: it runs once per enumeration, whatever the number of nested collections
    [Fact]
    public void EnumerateEvents_DeepNode_ChecksTheCyclesOnce()
    {
        // The time is quadratic when each of the items is checked again: billions of visits instead of thousands
        const int ItemCount = 50_000;
        var items = new YamlSequence();
        for (var i = 0; i < ItemCount; i++)
        {
            items.Add(new YamlSequence());
        }

        YamlNode node = items;
        for (var i = 0; i < 256; i++)
        {
            node = new YamlSequence { node };
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var enumerator = node.EnumerateEvents().GetEnumerator();
        Assert.Equal((ItemCount + 257) * 2, Count(enumerator));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"The enumeration took {stopwatch.Elapsed}");

        // The nodes can change between two enumerations
        items.Add(node);
        enumerator.Reset();
        Assert.Contains("contains itself", Assert.Throws<YamlException>(() => Count(enumerator)).Message);

        static int Count(IEnumerator<ParsingEvent> enumerator)
        {
            var count = 0;
            while (enumerator.MoveNext())
            {
                count++;
            }

            return count;
        }
    }

    [Fact]
    public void NodeAddedSeveralTimes_IsNotACycle()
    {
        var shared = new YamlSequence { new YamlValue("a") };
        YamlNode node = new YamlSequence { shared, shared };
        for (var i = 0; i < 300; i++)
        {
            node = new YamlSequence { node };
        }

        Assert.HasCount(node.EnumerateEvents().Count(), node.DeepClone().EnumerateEvents());
        Assert.NotEmpty(node.ToString());
    }

    [Theory]
    [InlineData("- a\n-\n", "[a, null]")]
    [InlineData("-\n- ''\n- \"\"\n- ~\n", "[null, '', \"\", ~]")]
    [InlineData("- &a\n- !!str\n", "[&a , !!str ]")]
    public void NullItemWithoutText_StaysNullInAFlowSequence(string yaml, string expected)
    {
        var stream = YamlStream.Load(new StringReader(yaml));
        var sequence = (YamlSequence)stream[0].Contents!;
        sequence.Style = YamlStyle.Flow;

        Assert.Equal(expected, sequence.ToString());
        Assert.Equal(YamlSerializer.Deserialize<List<string?>>(yaml), sequence.ToObject<List<string?>>());
        Assert.Equal(YamlSerializer.Deserialize<List<string?>>(yaml), YamlSerializer.Deserialize<List<string?>>(stream.ToStringPreservingFormatting()));
    }

    [Fact]
    public void EmptyStringItem_StaysAStringInAFlowSequence()
    {
        var sequence = new YamlSequence { new YamlValue("a"), new YamlValue("") };
        sequence.Style = YamlStyle.Flow;

        Assert.Equal("[a, '']", sequence.ToString());
    }

    [Theory]
    [InlineData("x\n")]
    [InlineData("x\ny")]
    [InlineData("x y")]
    [InlineData("x,")]
    [InlineData("\uFEFF")]
    public void Anchor_InvalidName_Throws(string anchor)
    {
        Assert.Throws<ArgumentException>(() => new YamlValue("v") { Anchor = anchor });
        Assert.Throws<ArgumentException>(() => new YamlSequence { Anchor = anchor });
        Assert.Throws<YamlException>(() => new Events.AnchorAlias(anchor));
    }

    [Fact]
    public void Anchor_LoneSurrogate_Throws()
    {
        // Not a theory: an attribute cannot contain a lone surrogate
        Assert.Throws<ArgumentException>(() => new YamlValue("v") { Anchor = "a\uD83D" });
        Assert.Throws<YamlException>(() => new Events.AnchorAlias("\uDE00"));
    }

    [Fact]
    public void TagDirective_HandleWithALineBreak_Throws()
    {
        Assert.Throws<ArgumentException>(() => new Tokens.TagDirective("!a!\n", "tag:a"));
        Assert.Throws<ArgumentException>(() => new Tokens.TagDirective("!\n", "tag:a"));
    }

    [Fact]
    public void ReadmeExample_Load()
    {
        #region YamlStream_Load
        var stream = YamlStream.Load(new StringReader("""
            product:
              id: 1
              name: Sample product
            """));

        var document = stream[0];
        var root = (YamlMapping)document.Contents!;
        var product = (YamlMapping)root["product"]!;
        var name = ((YamlValue)product["name"]!).Value;
        Assert.Equal("Sample product", name);
        #endregion
    }

    [Fact]
    public void Load_InputLimits()
    {
        const string Yaml = "a: é\nb: !tag c\n";
        Check(new YamlSerializerOptions { MaxInputLength = 16 }, new YamlSerializerOptions { MaxInputLength = 15 });
        Check(new YamlSerializerOptions { MaxNodeCount = 5 }, new YamlSerializerOptions { MaxNodeCount = 4 });
        Check(new YamlSerializerOptions { MaxTagLength = 4 }, new YamlSerializerOptions { MaxTagLength = 3 });

        static void Check(YamlSerializerOptions accepted, YamlSerializerOptions rejected)
        {
            Assert.HasCount(1, YamlStream.Load(new StringReader(Yaml), accepted));
            Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(Yaml), rejected));
        }
    }

    // The limits are the ones of an input: the text that the library writes to convert a value is not one
    [Fact]
    public void FromObject_InputLimits_DoNotApply()
    {
        var options = new YamlSerializerOptions { MaxInputLength = 1, MaxNodeCount = 1, MaxTagLength = 1 };
        Assert.IsType<YamlSequence>(YamlNode.FromObject(new[] { 1, 2, 3 }, options));
    }

    [Fact]
    public void ReadmeExample_LoadWithOptions()
    {
        #region YamlStream_LoadWithOptions
        var options = new YamlSerializerOptions { MaxAliasExpansionNodeCount = 1_000 };

        using var reader = new StringReader("""
            base: &base { name: default }
            copy: *base
            """);

        var stream = YamlStream.Load(reader, options);
        #endregion

        Assert.HasCount(1, stream);
    }

    [Fact]
    public void Documentation_MultipleDocuments()
    {
        #region YamlStream_MultipleDocuments
        var stream = YamlStream.Load(new StringReader("""
            name: first
            ---
            name: second
            """));

        var names = new List<string>();
        foreach (var document in stream)
        {
            var root = (YamlMapping)document.Contents!;
            names.Add(((YamlValue)root["name"]!).Value);
        }

        Assert.Equal(["first", "second"], names);
        #endregion
    }

    [Fact]
    public void Documentation_Navigate()
    {
        #region YamlMapping_Navigate
        var stream = YamlStream.Load(new StringReader("""
            services:
              web:
                image: nginx
                ports: [80, 443]
              cache:
                image: redis
            """));

        var services = (YamlMapping)((YamlMapping)stream[0].Contents!)["services"]!;

        var images = new List<string>();
        foreach (var (name, service) in services)
        {
            var image = ((YamlMapping)service!)["image"] as YamlValue;
            images.Add($"{((YamlValue)name).Value}={image?.Value}");
        }

        Assert.Equal(["web=nginx", "cache=redis"], images);

        var web = (YamlMapping)services["web"]!;
        Assert.True(web.TryGetValue("ports", out var ports));
        Assert.Equal(YamlStyle.Flow, ((YamlSequence)ports).Style);
        Assert.Equal(["80", "443"], ((YamlSequence)ports).Select(port => ((YamlValue)port).Value));
        #endregion
    }

    [Fact]
    public void Documentation_Edit()
    {
        #region YamlMapping_Edit
        var stream = YamlStream.Load(new StringReader("""
            name: api
            replicas: 2
            ports:
              - 80
            """));

        var root = (YamlMapping)stream[0].Contents!;
        root["replicas"] = new YamlValue(3);
        ((YamlSequence)root["ports"]!).Add(new YamlValue(443));
        root.Remove("name");
        root["image"] = new YamlValue("nginx");

        using var writer = new StringWriter { NewLine = "\n" };
        stream.WriteTo(writer);
        Assert.Equal("""
            replicas: 3
            ports:
              - 80
              - 443
            image: nginx

            """, writer.ToString());
        #endregion
    }

    [Fact]
    public void Documentation_Create()
    {
        #region YamlMapping_Create
        var ports = new YamlSequence { new YamlValue(80), new YamlValue(443) };
        ports.Style = YamlStyle.Flow;

        var root = new YamlMapping
        {
            { new YamlValue("name"), new YamlValue("api") },
            { new YamlValue("ports"), ports },
            { new YamlValue("debug"), new YamlValue(false) },
        };

        var stream = new YamlStream { new YamlStreamDocument { Contents = root } };

        using var writer = new StringWriter { NewLine = "\n" };
        stream.WriteTo(writer);
        Assert.Equal("""
            name: api
            ports: [80, 443]
            debug: false

            """, writer.ToString());
        #endregion
    }

    [Fact]
    public void ReadYamlReference()
    {
        using var file = Utils.GetResourceStream("YamlReferenceCard.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        var collectionIndicators = (YamlMapping)((YamlMapping)stream[0].Contents!)["Collection indicators"]!;

        var firstCollectionIndicator = collectionIndicators.Keys.First();

        Assert.Equal("? ", firstCollectionIndicator.ToObject<string>());

        var firstCollectionIndicatorValue = collectionIndicators[firstCollectionIndicator];

        collectionIndicators[0] = new KeyValuePair<YamlNode, YamlNode?>(
            new YamlValue(":-)"),
            firstCollectionIndicatorValue
        );

        var serialized = new StringBuilder();

        using var writer = new StringWriter(serialized);
        stream.WriteTo(writer);

        stream = YamlStream.Load(new StringReader(serialized.ToString()));

        collectionIndicators = (YamlMapping)((YamlMapping)stream[0].Contents!)["Collection indicators"]!;

        firstCollectionIndicator = collectionIndicators.Keys.First();

        Assert.Equal(":-)", firstCollectionIndicator.ToObject<string>());
    }

    [Fact]
    public void YamlValue()
    {
        using var file = Utils.GetResourceStream("test6.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        var value = (YamlValue)stream[0].Contents!;

        Assert.Equal(3.14f, value.ToObject<float>());

        stream[0].Contents = new YamlValue(double.PositiveInfinity);

        var serialized = new StringBuilder();

        using var writer = new StringWriter(serialized);
        stream.WriteTo(writer);

        stream = YamlStream.Load(new StringReader(serialized.ToString()));

        value = (YamlValue)stream[0].Contents!;

        Assert.Equal(float.PositiveInfinity, value.ToObject<float>());
    }

    [Fact]
    public void YamlValue_FloatingPointSpecialValues_UseYamlSpellings()
    {
        Assert.Equal(".inf", new YamlValue(double.PositiveInfinity).Scalar.Value);
        Assert.Equal("-.inf", new YamlValue(float.NegativeInfinity).Scalar.Value);
        Assert.Equal(".nan", new YamlValue(Half.NaN).Scalar.Value);
        Assert.Equal("-0.0", new YamlValue(-0.0).Scalar.Value);
        Assert.Equal("-0.0", new YamlValue(-0.0f).Scalar.Value);
        Assert.Equal("0.1", new YamlValue(0.1f).Scalar.Value);
    }

    [Fact]
    public void FromObject()
    {
        var stream = new YamlStream();
        var document = new YamlStreamDocument();
        stream.Add(document);

        var sequence = (YamlSequence)YamlNode.FromObject(new[] { "item 4", "item 5", "item 6" }, expectedType: typeof(string[]));

        sequence.SequenceStart = new SequenceStart(sequence.SequenceStart.Anchor, sequence.SequenceStart.Tag, true, YamlStyle.Flow);

        stream[0].Contents = sequence;

        var serialized = new StringBuilder();

        using var writer = new StringWriter(serialized);
        stream.WriteTo(writer, true);

        Assert.Equal("[item 4, item 5, item 6]", serialized.ToString().Trim());
    }

    [Fact]
    public void DeepClone()
    {
        using var file = Utils.GetResourceStream("test11.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        var serialized = new StringBuilder();
        using var writer = new StringWriter(serialized);
        stream.WriteTo(writer, true);

        var clone = (YamlStream)stream.DeepClone();

        ((YamlMapping)((YamlMapping)clone[0].Contents!)[2].Value!)[new YamlValue("key 2")] = new YamlValue("value 3");

        var serialized2 = new StringBuilder();
        using var writer2 = new StringWriter(serialized2);
        stream.WriteTo(writer2, true);

        Assert.Equal(serialized.ToString(), serialized2.ToString());

        var serialized3 = new StringBuilder();
        using var writer3 = new StringWriter(serialized3);
        clone.WriteTo(writer3, true);

        Assert.NotEqual(serialized.ToString(), serialized3.ToString());
    }

    [Fact]
    public void MappingStringKey()
    {
        using var file = Utils.GetResourceStream("test11.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        Assert.Equal("value 2", ((YamlMapping)((YamlMapping)stream[0].Contents!)[2].Value!)["key 2"]!.ToObject<string>());

        ((YamlMapping)((YamlMapping)stream[0].Contents!)[2].Value!)["key 3"] = new YamlValue("value 3");

        Assert.Equal("key 3", ((YamlMapping)((YamlMapping)stream[0].Contents!)[2].Value!)[2].Key!.ToObject<string>());
        Assert.Equal("value 3", ((YamlMapping)((YamlMapping)stream[0].Contents!)[2].Value!)[2].Value!.ToObject<string>());
    }


    [Fact]
    public void AllowMissingKeyLookup()
    {
        using var file = Utils.GetResourceStream("test11.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        Assert.Null(((YamlMapping)stream[0].Contents!)["Bla"]);
    }


    [Fact]
    public void ToStringTest()
    {
        using var file = Utils.GetResourceStream("test8.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        Assert.Equal("[item 1, item 2, item 3]", stream.ToString());
        Assert.Equal("[item 1, item 2, item 3]", stream[0].Contents!.ToString());
        Assert.Equal("item 1", ((YamlSequence)stream[0].Contents!)[0].ToString());
    }

    [Theory]
    [InlineData("a: |+\n  x\n\n\n")]
    [InlineData("a: |+\n\n")]
    [InlineData("a: >+\n\n")]
    [InlineData("a: >+\n  x\n\n")]
    [InlineData("a: |\n  x\n")]
    [InlineData("a: |-\n  x\n")]
    [InlineData("a: |2\n   x\n")]
    [InlineData("a: x\u00A0")]
    [InlineData("a: x\u2003")]
    [InlineData("a: \"x\\u0085\"")]
    [InlineData("a: \"x\\u2028\"")]
    [InlineData("\u00A0k: x")]
    [InlineData("- \u3000")]
    [InlineData("--- |+\n\n")]
    [InlineData("--- |+\n  x\n\n")]
    [InlineData("a: ' '")]
    [InlineData("a: ''")]
    [InlineData("a:")]
    [InlineData("-")]
    public void ToString_KeepsTheValues(string yaml)
    {
        var stream = YamlStream.Load(new StringReader(yaml));
        var expected = GetValues(stream);

        Assert.Equal(expected, GetValues(YamlStream.Load(new StringReader(stream.ToString()))));
        Assert.Equal(expected, GetValues(YamlStream.Load(new StringReader(stream[0].ToString()))));
        Assert.Equal(expected, GetValues(YamlStream.Load(new StringReader(stream[0].Contents!.ToString()))));

        static string[] GetValues(YamlStream stream) => [.. stream.EnumerateEvents().OfType<Events.Scalar>().Select(scalar => scalar.Value)];
    }

    [Fact]
    public void ToString_RemovesOnlyTheFinalLineBreakOfTheText()
    {
        Assert.Equal("a: x", new YamlMapping { ["a"] = new YamlValue("x") }.ToString());
        Assert.Equal("a: |+\n  x\n\n", YamlStream.Load(new StringReader("a: |+\n  x\n\n")).ToString().ReplaceLineEndings("\n"));
        Assert.Equal("", new YamlStream().ToString());
    }

    [Fact]
    public void StyleTest()
    {
        using var file = Utils.GetResourceStream("test10.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        var seq = (YamlSequence)(YamlContainer)stream[0]!.Contents!;
        Assert.Equal(YamlStyle.Block, seq.Style);
        Assert.Equal(YamlStyle.Block, ((YamlContainer)seq[2]).Style);
        Assert.Equal(YamlStyle.Block, ((YamlContainer)seq[3]).Style);

        seq.Style = YamlStyle.Flow;
        ((YamlContainer)seq[2]).Style = YamlStyle.Flow;
        ((YamlContainer)seq[3]).Style = YamlStyle.Flow;

        var serialized = new StringBuilder();
        using var writer = new StringWriter(serialized);
        stream.WriteTo(writer, true);
        Assert.Single(serialized.ToString().Split(new[] { "\r\n" }, System.StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void UnsafeTagTest()
    {
        using var file = Utils.GetResourceStream("dictionaryExplicit.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        var options = new YamlSerializerOptions() { UnsafeAllowDeserializeFromTagTypeName = true };
        var dict = stream[0]!.Contents!.ToObject<object>(options)!;

        Assert.Equal(typeof(Dictionary<string, int>), dict.GetType());
        Assert.Equal("!System.Collections.Generic.Dictionary`2[System.String,System.Int32],mscorlib", stream[0]!.Contents!.Tag);

        stream[0]!.Contents!.Tag = "!System.Collections.Generic.Dictionary`2[System.String,System.Double],mscorlib";

        var dict2 = stream[0]!.Contents!.ToObject<object>(options)!;

        Assert.Equal(typeof(Dictionary<string, double>), dict2.GetType());
    }


    [Fact]
    public void ScalarStyleTest()
    {
        using var file = Utils.GetResourceStream("test6.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        var value = (YamlValue)stream[0]!.Contents!;
        Assert.Equal(ScalarStyle.DoubleQuoted, value.Style);

        value.Style = ScalarStyle.Plain;

        var serialized = new StringBuilder();
        using var writer = new StringWriter(serialized);
        stream.WriteTo(writer, true);
        Assert.StartsWith("!!float 3.14", serialized.ToString());
    }

    [Fact]
    public void IsCanonicalTest()
    {
        using var file = Utils.GetResourceStream("test6.yaml");

        using var fileStream = new StreamReader(file);
        var stream = YamlStream.Load(fileStream);

        var value = (YamlValue?)stream[0]!.Contents;
        Assert.NotNull(value);
        Assert.True(value.IsCanonical);

        value.IsPlainImplicit = true;
        value.Style = ScalarStyle.Plain;

        var serialized = new StringBuilder();
        using var writer = new StringWriter(serialized);
        stream.WriteTo(writer, true);
        Assert.StartsWith("3.14", serialized.ToString());
    }

    // A load that fails in a collection leaves nothing of it to the next load on the thread
    [Fact]
    public void Load_AfterAFailedLoad_ReadsTheNewNodesOnly()
    {
        Assert.Throws<SyntaxErrorException>(() => YamlStream.Load(new StringReader("a:\n  b: [1, 2\nc: 3\n")));
        Assert.Throws<SyntaxErrorException>(() => YamlStream.Load(new StringReader("- x\n- [y\n")));

        var mapping = (YamlMapping)YamlStream.Load(new StringReader("d: {e: 4}\nf: [5]\n"))[0].Contents!;

        Assert.Equal(["d", "f"], mapping.Keys.Select(key => ((YamlValue)key).Value));
        Assert.Equal("4", ((YamlValue)((YamlMapping)mapping["d"]!)["e"]!).Value);
        Assert.Equal(["5"], ((YamlSequence)mapping["f"]!).Select(item => ((YamlValue)item).Value));
    }

    // The emitter writes the nodes directly, without their events: the text is the one of the events, for every document of
    // the YAML test suite and of the corpus, for nodes built in code, and for every setting of the emitter
    [Fact]
    public void WriteTo_WritesTheTextOfTheEvents()
    {
        var models = new List<IYamlModelNode>();
        var texts = YamlTestSuite.All.Where(testCase => !testCase.Error).Select(testCase => testCase.Yaml)
            .Concat(typeof(YamlNodeTest).Assembly.GetManifestResourceNames().Where(name => name.EndsWith(".yaml", StringComparison.Ordinal)).Select(ReadResource));
        foreach (var text in texts)
        {
            YamlStream stream;
            try
            {
                stream = YamlStream.Load(new StringReader(text));
            }
            catch (YamlException)
            {
                continue;
            }

            models.Add(stream);
            foreach (var document in stream)
            {
                models.Add(document);
                if (document.Contents is not null)
                {
                    models.Add(document.Contents);
                }
            }
        }

        var emptyDocumentStream = new YamlStream();
        emptyDocumentStream.Add(new YamlStreamDocument());
        models.Add(emptyDocumentStream);
        var flowSequence = Sequence(Value("x"), Mapping((Value("a"), Value("b"))), Sequence());
        flowSequence.Style = YamlStyle.Flow;
        var flowMapping = Mapping((Value("a"), null), (Sequence(), Value("b")), (Value("c\nd"), Value("e")));
        flowMapping.Style = YamlStyle.Flow;
        var anchored = Value("anchored");
        anchored.Anchor = "a1";
        var tagged = Value("x");
        tagged.Tag = "tag:example.com,2000:x";
        models.Add(Mapping(
            (Value("a"), null),
            (Sequence(), Value("empty sequence key")),
            (Sequence(Value("1")), Value("sequence key")),
            (Mapping(), Value("empty mapping key")),
            (Mapping((Value("k"), Value("v"))), Value("mapping key")),
            (Value("line\nbreak"), Value("multiline key")),
            (Value(new string('k', 129)), Value("long key")),
            (Value(new string('k', 128)), Value("key of the maximum length")),
            (Value(string.Empty), Value("empty key")),
            (anchored, tagged),
            (Value("flow"), flowSequence),
            (Value("flow mapping"), flowMapping),
            (Value("nested"), Sequence(Sequence(Value("a"), Value(string.Empty)), Mapping((Value("b"), Value("c"))))),
            (Value("styles"), Sequence(Value("literal\ntext\n", ScalarStyle.Literal), Value("folded text", ScalarStyle.Folded), Value("'quoted'", ScalarStyle.SingleQuoted), Value("   ")))));
        models.Add(new YamlSequence());
        models.Add(new YamlMapping());
        models.Add(new YamlValue(string.Empty));

        var settings = new (int BestIndent, int BestWidth, bool IsCanonical, bool ForceIndentLess, bool EmitKeyQuoted)[]
        {
            (2, int.MaxValue, false, false, false),
            (4, 20, false, false, false),
            (2, 10, false, true, false),
            (2, int.MaxValue, true, false, false),
            (3, int.MaxValue, false, false, true),
        };
        var count = 0;
        foreach (var model in models)
        {
            foreach (var setting in settings)
            {
                foreach (var suppressDocumentTags in new[] { false, true })
                {
                    foreach (var declaredTags in model is YamlNode ? new TagDirectiveCollection?[] { null, [] } : [null])
                    {
                        Assert.Equal(Write(model, setting, suppressDocumentTags, declaredTags, writesEvents: true), Write(model, setting, suppressDocumentTags, declaredTags, writesEvents: false));
                        count++;
                    }
                }
            }
        }

        Assert.True(count > 5000, $"Only {count} texts were compared");

        static string ReadResource(string name)
        {
            using var reader = new StreamReader(typeof(YamlNodeTest).Assembly.GetManifestResourceStream(name)!);
            return reader.ReadToEnd();
        }

        static YamlValue Value(string value, ScalarStyle style = ScalarStyle.Any) => new(value) { Style = style };

        static YamlSequence Sequence(params YamlNode[] items)
        {
            var sequence = new YamlSequence();
            foreach (var item in items)
            {
                sequence.Add(item);
            }

            return sequence;
        }

        static YamlMapping Mapping(params (YamlNode Key, YamlNode? Value)[] entries)
        {
            var mapping = new YamlMapping();
            foreach (var (key, value) in entries)
            {
                mapping.Add(key, value);
            }

            return mapping;
        }

        static string Write(IYamlModelNode model, (int BestIndent, int BestWidth, bool IsCanonical, bool ForceIndentLess, bool EmitKeyQuoted) setting, bool suppressDocumentTags, TagDirectiveCollection? declaredTags, bool writesEvents)
        {
            var writer = new StringWriter();
            var emitter = new Emitter(writer, setting.BestIndent, setting.BestWidth, setting.IsCanonical, setting.ForceIndentLess, setting.EmitKeyQuoted);
            try
            {
                YamlModelText.WriteTo(model, emitter, suppressDocumentTags, declaredTags, writesEvents);
            }
            catch (YamlException exception)
            {
                return writer + "<" + exception.GetType().Name + ": " + exception.Message + ">";
            }

            return writer.ToString();
        }
    }

    // The scan of the nodes, which skips the walk of a document without a tag that needs a directive, gives the directives
    // of the walk, for every document of the YAML test suite and for built nodes with tags
    [Fact]
    public void GetTagDirectives_ScanGivesTheDirectivesOfTheWalk()
    {
        var documents = new List<YamlStreamDocument>();
        foreach (var testCase in YamlTestSuite.All.Where(testCase => !testCase.Error))
        {
            try
            {
                documents.AddRange(YamlStream.Load(new StringReader(testCase.Yaml)));
            }
            catch (YamlException)
            {
            }
        }

        foreach (var tag in new[] { "tag.com,2000:app/foo", "example.com/x", "example.com/a#b", "tag:example.com,2000:app/x", "!local", "http://example.com/x", "x" })
        {
            var tagged = new YamlValue("v") { Tag = tag };
            var nested = new YamlMapping();
            nested.Add(new YamlValue("k"), new YamlSequence { new YamlValue("a"), tagged });
            documents.Add(new YamlStreamDocument { Contents = nested });
            documents.Add(new YamlStreamDocument { Contents = new YamlValue("root") { Tag = tag } });
        }

        var count = 0;
        foreach (var document in documents)
        {
            foreach (var keepDeclared in new[] { false, true })
            {
                var declared = document.DocumentStart.Tags;
                var expected = YamlModelText.GetTagDirectives(document.Contents, declared, keepDeclared, out _, scansNodesFirst: false);
                var actual = YamlModelText.GetTagDirectives(document.Contents, declared, keepDeclared, out _);
                Assert.Equal(Format(expected), Format(actual));
                Assert.Equal(ReferenceEquals(expected, declared), ReferenceEquals(actual, declared));
                count++;
            }
        }

        Assert.True(count > 500, $"Only {count} documents were compared");

        static string? Format(TagDirectiveCollection? tags) => tags is null ? null : string.Join(' ', tags.Select(tag => tag.Handle + "=" + tag.Prefix));
    }

    // A tree deeper than what the emitter writes directly, which only code can build, gets its events: it is written whatever
    // its depth, as the stream, a document or a node, with the text of the events
    [Theory]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(20_000)]
    public void WriteTo_DeepTree_WritesTheTextOfTheEvents(int depth)
    {
        YamlNode node = new YamlValue("leaf");
        for (var i = 0; i < depth - 1; i++)
        {
            if (i % 2 == 0)
            {
                var sequence = new YamlSequence();
                sequence.Add(node);
                node = sequence;
            }
            else
            {
                var mapping = new YamlMapping();
                mapping.Add(new YamlValue("k"), node);
                node = mapping;
            }
        }

        var document = new YamlStreamDocument { Contents = node };
        var stream = new YamlStream();
        stream.Add(document);
        foreach (var model in new IYamlModelNode[] { stream, document, node })
        {
            foreach (var declaredTags in model is YamlNode ? new TagDirectiveCollection?[] { null, [] } : [null])
            {
                Assert.Equal(Write(model, declaredTags, writesEvents: true), Write(model, declaredTags, writesEvents: false));
            }
        }

        Assert.Contains("leaf", node.ToString(), StringComparison.Ordinal);

        static string Write(IYamlModelNode model, TagDirectiveCollection? declaredTags, bool writesEvents)
        {
            var writer = new StringWriter();
            YamlModelText.WriteTo(model, new Emitter(writer), suppressDocumentTags: false, declaredTags, writesEvents);
            return writer.ToString();
        }
    }

    // Two keys with the same text are different nodes: a lookup by text finds the first one
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void Mapping_StringLookup_FindsTheFirstKeyWithTheText(int otherKeyCount)
    {
        var yaml = string.Concat(Enumerable.Range(0, otherKeyCount).Select(i => "other" + i.ToString(CultureInfo.InvariantCulture) + ": x\n")) + "a: 1\n!!str a: 2\n";
        var mapping = (YamlMapping)YamlStream.Load(new StringReader(yaml))[0].Contents!;

        Assert.Equal("1", ((YamlValue)mapping["a"]!).Value);
        Assert.True(mapping.ContainsKey("a"));
        Assert.True(mapping.Remove("a"));
        Assert.Equal("2", ((YamlValue)mapping["a"]!).Value);
    }

    [Fact]
    public void Mapping_ReplacingKeyByIndex_RemovesPreviousKeyFromStringLookup()
    {
        var mapping = new YamlMapping();
        mapping["a"] = new YamlValue("1");

        mapping[0] = new KeyValuePair<YamlNode, YamlNode?>(new YamlValue("b"), new YamlValue("2"));

        Assert.False(mapping.ContainsKey("a"));
        Assert.Null(mapping["a"]);
        Assert.True(mapping.ContainsKey("b"));
        Assert.HasCount(1, mapping);
    }

    [Fact]
    public void Mapping_ValuesAndCopyTo_FollowKeyOrder()
    {
        var mapping = new YamlMapping();
        mapping["a"] = new YamlValue("1");
        mapping["b"] = new YamlValue("2");
        mapping.Remove("a");
        mapping["c"] = new YamlValue("3");

        Assert.Equal(new[] { "b", "c" }, mapping.Keys.Select(key => ((YamlValue)key).Value).ToArray());
        Assert.Equal(new[] { "2", "3" }, mapping.Values.Select(value => ((YamlValue)value!).Value).ToArray());

        var pairs = new KeyValuePair<YamlNode, YamlNode?>[2];
        ((ICollection<KeyValuePair<YamlNode, YamlNode?>>)mapping).CopyTo(pairs, 0);
        Assert.Equal(new[] { "b", "c" }, pairs.Select(pair => ((YamlValue)pair.Key).Value).ToArray());
    }

    [Fact]
    public void Mapping_Keys_IsReadOnly()
    {
        var mapping = new YamlMapping();
        mapping["a"] = new YamlValue("1");

        Assert.True(mapping.Keys.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => mapping.Keys.Clear());
        Assert.True(mapping.Values.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => mapping.Values.Clear());
        Assert.HasCount(1, mapping);
    }

    // The keys and the values are views of the mapping, which show its changes
    [Fact]
    public void Mapping_KeysAndValues_ShowTheChanges()
    {
        var mapping = new YamlMapping();
        var keys = mapping.Keys;
        var values = mapping.Values;

        mapping["a"] = new YamlValue("1");
        mapping["b"] = new YamlValue("2");
        mapping["a"] = new YamlValue("3");

        Assert.Equal(new[] { "a", "b" }, keys.Select(key => ((YamlValue)key).Value).ToArray());
        Assert.Equal(new[] { "3", "2" }, values.Select(value => ((YamlValue)value!).Value).ToArray());
        Assert.Same(values, mapping.Values);
    }

    [Fact]
    public void Mapping_ContainsPair_ComparesValue()
    {
        var mapping = new YamlMapping();
        var key = new YamlValue("a");
        var value = new YamlValue("1");
        mapping.Add(key, value);
        var collection = (ICollection<KeyValuePair<YamlNode, YamlNode?>>)mapping;

        Assert.Contains(new KeyValuePair<YamlNode, YamlNode?>(key, value), collection);
        Assert.DoesNotContain(new KeyValuePair<YamlNode, YamlNode?>(key, new YamlValue("1")), collection);
    }

    [Fact]
    public void ToObject_KeepChompedScalar_KeepsTrailingLineBreaks()
    {
        var stream = YamlStream.Load(new StringReader("--- |+\n  a\n\n"));

        Assert.Equal("a\n\n", stream[0].Contents!.ToObject<string>());
    }

    [Fact]
    public void Value_SettingTag_WritesTag()
    {
        var mapping = new YamlMapping();
        mapping["k"] = new YamlValue("x") { Tag = "tag:example.com,2000:foo" };

        Assert.Equal("k: !<tag:example.com,2000:foo> x", mapping.ToString());
    }

    [Fact]
    public void TagThatIsNotAUri_IsWrittenWithADirective()
    {
        // A %TAG prefix does not need a URI scheme, unlike a verbatim tag: the tag is written with the handle of a directive
        var stream = YamlStream.Load(new StringReader("%TAG !e! tag.com,2000:app/\n%TAG !u! tag:example.com,2000:\n---\na: !e!foo x\nb: !u!bar y\n"));
        var root = (YamlMapping)stream[0].Contents!;

        Assert.Equal("tag.com,2000:app/foo", root["a"]!.Tag);
        Assert.Equal("%TAG !e! tag.com,2000:app/\n%TAG !u! tag:example.com,2000:\n---\na: !e!foo x\nb: !u!bar y\n", WriteTo(stream, suppressDocumentTags: false));

        // Without the directives of the document, the ones that a tag needs are kept, and a node alone gets a new one
        Assert.Equal("%TAG !e! tag.com,2000:app/\n---\na: !e!foo x\nb: !<tag:example.com,2000:bar> y\n", WriteTo(stream, suppressDocumentTags: true));
        Assert.Equal("%TAG !t! tag.com,2000:app/\n--- !t!foo x", root["a"]!.ToString().ReplaceLineEndings("\n"));
        Assert.Equal("x", root["a"]!.ToObject<string>());

        // A tag of one character has no prefix and suffix for a directive, and no verbatim form
        Assert.Equal("%TAG !t! y\n--- !t!-light v", new YamlValue("v") { Tag = "y-light" }.ToString().ReplaceLineEndings("\n"));
        Assert.Throws<YamlException>(() => new YamlValue("v") { Tag = "a" }.ToString());

        // A prefix does not end between the two surrogates of a character
        Assert.Equal("\U0001F600b", YamlStream.Load(new StringReader(new YamlValue("v") { Tag = "\U0001F600b" }.ToString()))[0].Contents!.Tag);
        Assert.Throws<YamlException>(() => new YamlValue("v") { Tag = "\U0001F600" }.ToString());

        root["c"] = new YamlValue("z") { Tag = "other.org,2000:baz" };
        Assert.Equal("%TAG !e! tag.com,2000:app/\n%TAG !u! tag:example.com,2000:\n%TAG !t! other.org,2000:\n---\na: !e!foo x\nb: !u!bar y\nc: !t!baz z\n", WriteTo(stream, suppressDocumentTags: false));

        static string WriteTo(YamlStream stream, bool suppressDocumentTags)
        {
            using var writer = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
            stream.WriteTo(writer, suppressDocumentTags);
            return writer.ToString().ReplaceLineEndings("\n");
        }
    }

    public static TheoryData<string> YamlTestSuiteJsonCases() => YamlTestSuite.Ids(testCase => !testCase.Error && testCase.Json is not null);

    [Theory]
    [MemberData(nameof(YamlTestSuiteJsonCases))]
    public void YamlTestSuite_LoadsAsJson(string id)
    {
        // in.json is the value of each document of in.yaml, with the core schema
        var testCase = YamlTestSuite.Get(id);
        var expected = YamlTestSuite.ReadJsonValues(testCase.Json!);
        var stream = YamlStream.Load(new StringReader(testCase.Yaml));
        Assert.HasCount(expected.Count, stream);
        for (var i = 0; i < expected.Count; i++)
        {
            YamlTestSuite.AssertJsonEqual(expected[i], stream[i].Contents?.ToObject<object>());
        }

        if (expected.Count is 1)
        {
            // Without Preserve, the serializer rejects the aliases when it reads into object
            var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
            YamlTestSuite.AssertJsonEqual(expected[0], YamlSerializer.Deserialize<object>(testCase.Yaml, options));
        }
    }

    // A mapping searches the keys of a small mapping and indexes the positions of the keys of a larger one: the entries,
    // the lookups and the errors are the ones of a list of entries, whatever the size and the changes. A lookup by text
    // finds the first key with this text, also when keys share a text. A larger mapping indexes the texts of its keys
    // too, so a key changes its text only in a small mapping.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void YamlMapping_Operations_BehaveLikeAListOfEntries(int seed)
    {
        var random = new Random(seed);
        var mapping = new YamlMapping();
        var expected = new List<KeyValuePair<YamlNode, YamlNode?>>();
        var nodes = Enumerable.Range(0, 30).Select(i => (YamlNode)new YamlValue("key" + (i % 24).ToString(CultureInfo.InvariantCulture))).ToArray();
        int IndexOfText(string text) => expected.FindIndex(entry => ((YamlValue)entry.Key).Value == text);
        for (var step = 0; step < 2000; step++)
        {
            var key = nodes[random.Next(nodes.Length)];
            var value = new YamlValue("value" + step.ToString(CultureInfo.InvariantCulture));
            var position = expected.FindIndex(entry => ReferenceEquals(entry.Key, key));
            switch (random.Next(8))
            {
                case 0:
                    if (position >= 0)
                    {
                        Assert.Throws<ArgumentException>(() => mapping.Add(key, value));
                    }
                    else
                    {
                        mapping.Add(key, value);
                        expected.Add(new(key, value));
                    }

                    break;

                case 1:
                    mapping[key] = value;
                    if (position >= 0)
                    {
                        expected[position] = new(key, value);
                    }
                    else
                    {
                        expected.Add(new(key, value));
                    }

                    break;

                case 2:
                    Assert.Equal(position >= 0, mapping.Remove(key));
                    if (position >= 0)
                    {
                        expected.RemoveAt(position);
                    }

                    break;

                case 3:
                    var index = random.Next(expected.Count + 1);
                    if (position >= 0)
                    {
                        Assert.Throws<ArgumentException>(() => mapping.Insert(index, new(key, value)));
                    }
                    else
                    {
                        mapping.Insert(index, new(key, value));
                        expected.Insert(index, new(key, value));
                    }

                    break;

                case 4 when expected.Count > 0:
                    var replaced = random.Next(expected.Count);
                    if (position >= 0 && position != replaced)
                    {
                        Assert.Throws<ArgumentException>(() => mapping[replaced] = new(key, value));
                    }
                    else
                    {
                        mapping[replaced] = new(key, value);
                        expected[replaced] = new(key, value);
                    }

                    break;

                case 5 when expected.Count > 0:
                    var removed = random.Next(expected.Count);
                    mapping.RemoveAt(removed);
                    expected.RemoveAt(removed);
                    break;

                case 6 when random.Next(20) == 0:
                    mapping.Clear();
                    expected.Clear();
                    break;

                case 7:
                    var text = "key" + random.Next(26).ToString(CultureInfo.InvariantCulture);
                    var textPosition = IndexOfText(text);
                    switch (random.Next(3))
                    {
                        case 0:
                            mapping[text] = value;
                            if (textPosition >= 0)
                            {
                                expected[textPosition] = new(expected[textPosition].Key, value);
                            }
                            else
                            {
                                expected.Add(new(mapping[expected.Count].Key, value));
                            }

                            break;

                        case 1:
                            Assert.Equal(textPosition >= 0, mapping.Remove(text));
                            if (textPosition >= 0)
                            {
                                expected.RemoveAt(textPosition);
                            }

                            break;

                        default:
                            if (expected.Count <= 8)
                            {
                                ((YamlValue)key).Value = text;
                            }

                            break;
                    }

                    break;
            }

            Assert.Equal(expected, mapping.ToList());
            Assert.HasCount(expected.Count, mapping);
            foreach (var node in nodes)
            {
                var expectedIndex = expected.FindIndex(entry => ReferenceEquals(entry.Key, node));
                Assert.Equal(expectedIndex >= 0, mapping.ContainsKey(node));
                var expectedValue = expectedIndex >= 0 ? expected[expectedIndex].Value : null;
                Assert.Equal(expectedIndex, mapping.IndexOf(new(node, expectedValue)));
                Assert.Equal(expectedIndex >= 0, ((ICollection<KeyValuePair<YamlNode, YamlNode?>>)mapping).Contains(new(node, expectedValue)));
                Assert.Equal(-1, mapping.IndexOf(new(node, new YamlValue("other"))));
                Assert.False(((ICollection<KeyValuePair<YamlNode, YamlNode?>>)mapping).Remove(new(node, new YamlValue("other"))));
                Assert.Same(expectedIndex >= 0 ? expected[expectedIndex].Value : null, mapping[node]);
                Assert.Equal(expectedIndex >= 0, mapping.TryGetValue(node, out var found));
                Assert.Same(expectedIndex >= 0 ? expected[expectedIndex].Value : null, found);
            }

            for (var i = 0; i < 26; i++)
            {
                var text = "key" + i.ToString(CultureInfo.InvariantCulture);
                var expectedIndex = IndexOfText(text);
                Assert.Equal(expectedIndex >= 0, mapping.ContainsKey(text));
                Assert.Same(expectedIndex >= 0 ? expected[expectedIndex].Value : null, mapping[text]);
                Assert.Equal(expectedIndex >= 0, mapping.TryGetValue(text, out var found));
                Assert.Same(expectedIndex >= 0 ? expected[expectedIndex].Value : null, found);
            }

            var clone = (YamlMapping)mapping.DeepClone();
            Assert.Equal(expected.Select(entry => ((YamlValue)entry.Key).Value + "=" + ((YamlValue)entry.Value!).Value), clone.Select(entry => ((YamlValue)entry.Key).Value + "=" + ((YamlValue)entry.Value!).Value));
        }
    }
}
