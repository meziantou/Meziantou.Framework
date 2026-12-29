using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlWriterTests
{
    [Fact]
    public void RootScalar_QuotesAndEscapesAsNeeded()
    {
        var cases = new (string Value, string ExpectedYaml)[]
        {
            ("plain", "plain"),
            ("", "''"),
            (" leading", "\" leading\""),
            ("trailing ", "\"trailing \""),
            ("a:b", "a:b"),
            ("a: b", "\"a: b\""),
            ("a:", "\"a:\""),
            ("a#b", "a#b"),
            ("4 ways to enable the latest C# features", "4 ways to enable the latest C# features"),
            ("a #b", "\"a #b\""),
            ("#a", "\"#a\""),
            ("a\nb", "\"a\\nb\""),
            ("\u0001", "\"\\u0001\""),
        };

        foreach (var @case in cases)
        {
            var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);
            writer.WriteScalar(@case.Value);

            Assert.Equal(@case.ExpectedYaml, buffer.ToString());
        }
    }

    [Theory]
    [InlineData(true, "4 ways to enable the latest C# features")]
    [InlineData(true, "a#b")]
    [InlineData(true, "12:30")]
    [InlineData(true, "https://example.com/a%20b")]
    [InlineData(true, "it's a plan")]
    [InlineData(true, "1|two")]
    [InlineData(true, "x@example.com")]
    // A flow indicator ends a plain scalar inside a flow collection, but carries no meaning in a block context.
    [InlineData(false, "a, b")]
    [InlineData(false, "a[0]")]
    public void Scalar_ThatNeedsNoQuotes_IsWrittenPlainAndRoundTrips(bool alsoInFlow, string value)
    {
        bool[] modes = alsoInFlow ? [true, false] : [true];
        foreach (var writeIndented in modes)
        {
            var options = new YamlSerializerOptions { WriteIndented = writeIndented };
            var yaml = YamlSerializer.Serialize(new TextContainer { Text = value }, options);

            Assert.Contains(value, yaml);
            Assert.DoesNotContain("\"", yaml);
            Assert.Equal(value, YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
        }
    }

    [Theory]
    [InlineData("a #b")]
    [InlineData("#a")]
    [InlineData("a: b")]
    [InlineData("a:")]
    [InlineData("[a]")]
    [InlineData("'a'")]
    [InlineData("%a")]
    public void Scalar_ThatNeedsQuotes_IsQuotedAndRoundTrips(string value)
    {
        foreach (var writeIndented in new[] { true, false })
        {
            var options = new YamlSerializerOptions { WriteIndented = writeIndented };
            var yaml = YamlSerializer.Serialize(new TextContainer { Text = value }, options);

            Assert.Contains("\"", yaml);
            Assert.Equal(value, YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
        }
    }

    [Theory]
    [InlineData(false, YamlSchemaKind.Core)]
    [InlineData(true, YamlSchemaKind.Core)]
    [InlineData(false, YamlSchemaKind.Failsafe)]
    [InlineData(true, YamlSchemaKind.Failsafe)]
    public void String_ThatReadsAsLargeInteger_RoundTripsAsString(bool useSchema, YamlSchemaKind schema)
    {
        var options = new YamlSerializerOptions { UseSchema = useSchema, Schema = schema };
        foreach (var text in new[] { "0b" + new string('1', 65), "-0x10000000000000000", "0x_1_0000_0000_0000_0000", "0o7777777777777777777777777", "123456789012345678901234567890", "18446744073709551615", "0xFFFFFFFFFFFFFFFF" })
        {
            var yaml = YamlSerializer.Serialize<object>(text, options);
            Assert.Equal(text, YamlSerializer.Deserialize<object>(yaml, options));

            var listYaml = YamlSerializer.Serialize(new List<object> { text }, options);
            var list = Assert.IsType<List<object?>>(YamlSerializer.Deserialize<object>(listYaml, options));
            Assert.Equal(text, Assert.Single(list));

            var keyYaml = YamlSerializer.Serialize(new Dictionary<object, int> { [text] = 1 }, options);
            var map = Assert.IsType<Dictionary<object, object?>>(YamlSerializer.Deserialize<object>(keyYaml, options));
            Assert.Equal(text, Assert.Single(map).Key);
        }
    }

    [Fact]
    public void PropertyName_WithDash_IsQuoted()
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);

        writer.WriteStartMapping();
        writer.WritePropertyName("-");
        writer.WriteScalar("x");
        writer.WriteEndMapping();

        Assert.Equal("\"-\": x", buffer.ToString());
    }

    [Fact]
    public void RootScalars_ForNumbersAndSpecialFloats_AreEmittedPlain()
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);

        writer.WriteStartSequence();
        writer.WriteScalar(42);
        writer.WriteScalar(1.5);
        writer.WriteScalar(double.PositiveInfinity);
        writer.WriteScalar(double.NegativeInfinity);
        writer.WriteScalar(double.NaN);
        writer.WriteEndSequence();

        Assert.Equal("- 42\n- 1.5\n- .inf\n- -.inf\n- .nan", buffer.ToString());
    }

    [Fact]
    public void Mapping_WithScalar_WritesOnSingleLine()
    {
        var options = new YamlSerializerOptions { WriteIndented = true, IndentSize = 2 };
        var writer = CreateWriter(options, out var buffer);

        writer.WriteStartMapping();
        writer.WritePropertyName("a");
        writer.WriteScalar("1");
        writer.WriteEndMapping();

        Assert.Equal("a: 1", buffer.ToString());
    }

    [Fact]
    public void Mapping_WithNestedMapping_WritesIndentedBlock()
    {
        var options = new YamlSerializerOptions { WriteIndented = true, IndentSize = 2 };
        var writer = CreateWriter(options, out var buffer);

        writer.WriteStartMapping();
        writer.WritePropertyName("parent");
        writer.WriteStartMapping();
        writer.WritePropertyName("child");
        writer.WriteScalar("x");
        writer.WriteEndMapping();
        writer.WriteEndMapping();

        Assert.Equal("parent:\n  child: x", buffer.ToString());
    }

    [Fact]
    public void Sequence_WithScalars_WritesDashLines()
    {
        var options = new YamlSerializerOptions { WriteIndented = true, IndentSize = 2 };
        var writer = CreateWriter(options, out var buffer);

        writer.WriteStartSequence();
        writer.WriteScalar("a");
        writer.WriteScalar("b");
        writer.WriteEndSequence();

        Assert.Equal("- a\n- b", buffer.ToString());
    }

    [Fact]
    public void Constructor_WithStringBuilder_WritesExpectedYaml()
    {
        var options = new YamlSerializerOptions { WriteIndented = true, IndentSize = 2 };
        var buffer = new System.Text.StringBuilder();
        var writer = new YamlWriter(buffer, options);

        writer.WriteStartMapping();
        writer.WritePropertyName("enabled");
        writer.WriteScalar(true);
        writer.WritePropertyName("port");
        writer.WriteScalar(5432);
        writer.WriteEndMapping();

        Assert.Equal("enabled: true\nport: 5432", buffer.ToString());
    }

    [Fact]
    public void CharacterScalar_WithSpecialCharacter_IsQuoted()
    {
        var options = new YamlSerializerOptions { WriteIndented = true, IndentSize = 2 };
        var writer = CreateWriter(options, out var buffer);

        writer.WriteStartSequence();
        writer.WriteScalar(':');
        writer.WriteEndSequence();

        Assert.Equal("- \":\"", buffer.ToString());
    }

    [Fact]
    public void EmptyContainers_AreWrittenInline()
    {
        var options = new YamlSerializerOptions { WriteIndented = true, IndentSize = 2 };
        var writer = CreateWriter(options, out var buffer);

        writer.WriteStartMapping();
        writer.WritePropertyName("emptyMap");
        writer.WriteStartMapping();
        writer.WriteEndMapping();
        writer.WritePropertyName("emptySeq");
        writer.WriteStartSequence();
        writer.WriteEndSequence();
        writer.WriteEndMapping();

        Assert.Equal("emptyMap: {}\nemptySeq: []", buffer.ToString());
    }

    [Fact]
    public void SequenceItem_EmptyMapping_WritesInline()
    {
        var options = new YamlSerializerOptions { WriteIndented = true, IndentSize = 2 };
        var writer = CreateWriter(options, out var buffer);

        writer.WriteStartSequence();
        writer.WriteStartMapping();
        writer.WriteEndMapping();
        writer.WriteEndSequence();

        Assert.Equal("- {}", buffer.ToString());
    }

    [Fact]
    public void NestedMapping_WithoutIndentation_UsesFlowStyleAndRoundTrips()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var yaml = YamlSerializer.Serialize(new Outer { Child = new Inner { Value = 1 }, Count = 2 }, options);

        Assert.Equal("{Child: {Value: 1}, Count: 2}\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<Outer>(yaml, options);
        Assert.NotNull(roundTrip);
        Assert.NotNull(roundTrip.Child);
        Assert.Equal(1, roundTrip.Child.Value);
        Assert.Equal(2, roundTrip.Count);
    }

    [Fact]
    public void DeeplyNestedMappings_WithoutIndentation_UseFlowStyleAndRoundTrip()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var yaml = YamlSerializer.Serialize(new Level1 { Level2 = new Level2 { Level3 = new Inner { Value = 42 } } }, options);

        Assert.Equal("{Level2: {Level3: {Value: 42}}}\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<Level1>(yaml, options);
        Assert.Equal(42, roundTrip?.Level2?.Level3?.Value);
    }

    [Fact]
    public void SequenceOfMappings_WithoutIndentation_UsesFlowStyleAndRoundTrips()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var yaml = YamlSerializer.Serialize(
            new ItemsContainer
            {
                Items = [new Item { A = 1, B = 2 }, new Item { A = 3, B = 4 }],
            },
            options);

        Assert.Equal("{Items: [{A: 1, B: 2}, {A: 3, B: 4}]}\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<ItemsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Items);
        Assert.HasCount(2, roundTrip.Items);
        Assert.Equal((1, 2), (roundTrip.Items[0].A, roundTrip.Items[0].B));
        Assert.Equal((3, 4), (roundTrip.Items[1].A, roundTrip.Items[1].B));
    }

    [Fact]
    public void SequenceOfSequences_WithoutIndentation_UsesFlowStyleAndRoundTrips()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var yaml = YamlSerializer.Serialize(new RowsContainer { Rows = [[1, 2], [3, 4]] }, options);

        Assert.Equal("{Rows: [[1, 2], [3, 4]]}\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<RowsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Rows);
        Assert.Equal([1, 2], roundTrip.Rows[0]);
        Assert.Equal([3, 4], roundTrip.Rows[1]);
    }

    [Fact]
    public void RootSequence_WithoutIndentation_UsesFlowStyleAndRoundTrips()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var yaml = YamlSerializer.Serialize(new[] { 1, 2, 3 }, options);

        Assert.Equal("[1, 2, 3]\n", yaml);
        Assert.Equal([1, 2, 3], YamlSerializer.Deserialize<int[]>(yaml, options));
    }

    [Fact]
    public void EmptyCollections_WithoutIndentation_UseFlowStyle()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var yaml = YamlSerializer.Serialize(new MapsContainer { Map = [], List = [] }, options);

        Assert.Equal("{Map: {}, List: []}\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<MapsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Map);
        Assert.Empty(roundTrip.Map);
        Assert.NotNull(roundTrip.List);
        Assert.Empty(roundTrip.List);
    }

    [Fact]
    public void ScalarsWithFlowIndicators_WithoutIndentation_AreQuotedAndRoundTrip()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var value = new TextContainer { Text = "a, b", Other = "x: y" };
        var yaml = YamlSerializer.Serialize(value, options);

        Assert.Equal("{Text: \"a, b\", Other: \"x: y\"}\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<TextContainer>(yaml, options);
        Assert.Equal("a, b", roundTrip?.Text);
        Assert.Equal("x: y", roundTrip?.Other);
    }

    [Fact]
    public void BlockSequenceItemStyle_WithoutIndentation_IsIgnored()
    {
        var options = new YamlSerializerOptions { WriteIndented = false, BlockSequenceMappingStyle = YamlSequenceItemStyle.Expanded };
        var yaml = YamlSerializer.Serialize(new ItemsContainer { Items = [new Item { A = 1, B = 2 }] }, options);

        Assert.Equal("{Items: [{A: 1, B: 2}]}\n", yaml);
    }

    [Fact]
    public void Anchors_WithoutIndentation_UseFlowStyleAndRoundTrip()
    {
        var options = new YamlSerializerOptions { WriteIndented = false, ReferenceHandling = YamlReferenceHandling.Preserve };
        var shared = new Item { A = 1, B = 2 };
        var yaml = YamlSerializer.Serialize(new ItemsContainer { Items = [shared, shared] }, options);

        Assert.Matches(@"^&\w+ \{Items: &\w+ \[&\w+ \{A: 1, B: 2\}, \*\w+\]\}\n$", yaml);

        var roundTrip = YamlSerializer.Deserialize<ItemsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Items);
        Assert.HasCount(2, roundTrip.Items);
        Assert.Same(roundTrip.Items[0], roundTrip.Items[1]);
        Assert.Equal((1, 2), (roundTrip.Items[0].A, roundTrip.Items[0].B));
    }

    [Fact]
    public void SequenceOfMappings_WithIndentSizeGreaterThanTwo_AlignsCompactItemsAndRoundTrips()
    {
        var options = new YamlSerializerOptions { IndentSize = 4 };
        var yaml = YamlSerializer.Serialize(new ItemsContainer { Items = [new Item { A = 1, B = 2 }] }, options);

        Assert.Equal("Items:\n    - A: 1\n      B: 2\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<ItemsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Items);
        var item = Assert.Single(roundTrip.Items);
        Assert.Equal((1, 2), (item.A, item.B));
    }

    [Fact]
    public void AnchoredSequenceItem_UsesExpandedStyleAndRoundTrips()
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        var shared = new Item { A = 1, B = 2 };
        var yaml = YamlSerializer.Serialize(new ItemsContainer { Items = [shared, shared] }, options);

        Assert.Matches("  - &\\w+\n    A: 1\n    B: 2\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<ItemsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Items);
        Assert.HasCount(2, roundTrip.Items);
        Assert.Same(roundTrip.Items[0], roundTrip.Items[1]);
        Assert.Equal((1, 2), (roundTrip.Items[0].A, roundTrip.Items[0].B));
    }

    [Fact]
    public void IndentBlockSequences_IsEnabledByDefault()
    {
        Assert.True(new YamlSerializerOptions().IndentBlockSequences);
    }

    [Fact]
    public void MappingValueSequence_WithIndentBlockSequencesDisabled_WritesDashesAtParentIndentation()
    {
        var options = new YamlSerializerOptions { IndentBlockSequences = false };
        var writer = CreateWriter(options, out var buffer);

        writer.WriteStartMapping();
        writer.WritePropertyName("tags");
        writer.WriteStartSequence();
        writer.WriteScalar("a");
        writer.WriteScalar("b");
        writer.WriteEndSequence();
        writer.WriteEndMapping();

        Assert.Equal("tags:\n- a\n- b", buffer.ToString());
    }

    [Fact]
    public void MappingValueSequence_WithIndentBlockSequencesDisabled_KeepsMappingsIndentedAndRoundTrips()
    {
        var options = new YamlSerializerOptions { IndentBlockSequences = false };
        var yaml = YamlSerializer.Serialize(new ItemsContainer { Items = [new Item { A = 1, B = 2 }] }, options);

        Assert.Equal("Items:\n- A: 1\n  B: 2\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<ItemsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Items);
        var item = Assert.Single(roundTrip.Items);
        Assert.Equal((1, 2), (item.A, item.B));
    }

    [Fact]
    public void MappingValueSequence_WithIndentBlockSequencesDisabledAndLargeIndentSize_IgnoresIndentSizeForSequences()
    {
        var options = new YamlSerializerOptions { IndentBlockSequences = false, IndentSize = 4 };
        var yaml = YamlSerializer.Serialize(new Outer { Child = new Inner { Value = 1 }, Count = 2 }, options);

        Assert.Equal("Child:\n    Value: 1\nCount: 2\n", yaml);

        var listYaml = YamlSerializer.Serialize(new MapsContainer { List = [1, 2] }, options);
        Assert.Equal("Map: null\nList:\n- 1\n- 2\n", listYaml);
    }

    [Fact]
    public void NestedSequence_WithIndentBlockSequencesDisabled_IsStillIndentedAndRoundTrips()
    {
        var options = new YamlSerializerOptions { IndentBlockSequences = false };
        var yaml = YamlSerializer.Serialize(new RowsContainer { Rows = [[1, 2], [3]] }, options);

        Assert.Equal("Rows:\n-\n  - 1\n  - 2\n-\n  - 3\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<RowsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Rows);
        Assert.HasCount(2, roundTrip.Rows);
        Assert.Equal([1, 2], roundTrip.Rows[0]);
        Assert.Equal([3], roundTrip.Rows[1]);
    }

    [Fact]
    public void SequenceInsideCompactSequenceItem_WithIndentBlockSequencesDisabled_AlignsWithItsMappingAndRoundTrips()
    {
        var options = new YamlSerializerOptions { IndentBlockSequences = false };
        var yaml = YamlSerializer.Serialize(new TagsContainer { Items = [new TaggedItem { Name = "a", Tags = ["x", "y"] }] }, options);

        Assert.Equal("Items:\n- Name: a\n  Tags:\n  - x\n  - y\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<TagsContainer>(yaml, options);
        Assert.NotNull(roundTrip?.Items);
        var item = Assert.Single(roundTrip.Items);
        Assert.Equal("a", item.Name);
        Assert.Equal(["x", "y"], item.Tags);
    }

    [Fact]
    public void IndentBlockSequences_WithoutIndentation_IsIgnored()
    {
        var options = new YamlSerializerOptions { WriteIndented = false, IndentBlockSequences = false };
        var yaml = YamlSerializer.Serialize(new ItemsContainer { Items = [new Item { A = 1, B = 2 }] }, options);

        Assert.Equal("{Items: [{A: 1, B: 2}]}\n", yaml);
    }

    [Fact]
    public void StringStyle_DefaultsToAny()
    {
        Assert.Equal(ScalarStyle.Any, new YamlSerializerOptions().ScalarStylePreferences.StringStyle);
    }

    [Fact]
    public void StringStyle_WithUndefinedValue_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new YamlScalarStylePreferences { StringStyle = (ScalarStyle)42 });
        Assert.Throws<ArgumentOutOfRangeException>(() => CreateWriter(new YamlSerializerOptions(), out _).PushStringStyle((ScalarStyle)42));
        Assert.Throws<ArgumentOutOfRangeException>(() => new YamlStringStyleAttribute((ScalarStyle)42));
    }

    [Fact]
    public void StringStyle_Literal_WritesBlockScalarAndRoundTrips()
    {
        var value = new TextContainer { Text = "line1\nline2", Other = "end" };
        var yaml = YamlSerializer.Serialize(value, StringStyleOptions(ScalarStyle.Literal));

        Assert.Equal("Text: |-\n  line1\n  line2\nOther: |-\n  end\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<TextContainer>(yaml, StringStyleOptions(ScalarStyle.Literal));
        Assert.Equal("line1\nline2", roundTrip?.Text);
        Assert.Equal("end", roundTrip?.Other);
    }

    [Theory]
    [InlineData("a 🚀\nb\n", ScalarStyle.Literal, "|\n  a 🚀\n  b\n")]
    [InlineData("🚀\n𝒳 b", ScalarStyle.Literal, "|-\n  🚀\n  𝒳 b\n")]
    [InlineData("a 🚀\nb\n", ScalarStyle.Folded, ">\n  a 🚀\n\n  b\n")]
    [InlineData("a \uFFFF\nb\n", ScalarStyle.Literal, "\"a \\uFFFF\\nb\\n\"\n")]
    public void StringStyle_Block_WritesTheCharactersOutsideOfTheBasicMultilingualPlane(string text, ScalarStyle style, string expected)
    {
        var options = StringStyleOptions(style);
        var yaml = YamlSerializer.Serialize(text, options);

        Assert.Equal(expected, yaml);
        Assert.Equal(text, YamlSerializer.Deserialize<string>(yaml, options));
        Assert.Equal(yaml, Encoding.UTF8.GetString(YamlSerializer.SerializeToUtf8Bytes(text, options)));
    }

    [Fact]
    public void StringStyle_Literal_PicksTheChompingIndicatorFromTheTrailingLineBreaks()
    {
        var cases = new (string Value, string ExpectedIndicator)[]
        {
            ("a\nb", "|-"),
            ("a\nb\n", "|"),
            ("a\nb\n\n", "|+"),
            ("a\nb\n\n\n", "|+"),
        };

        foreach (var @case in cases)
        {
            var options = StringStyleOptions(ScalarStyle.Literal);
            var yaml = YamlSerializer.Serialize(new TextContainer { Text = @case.Value }, options);

            Assert.StartsWith("Text: " + @case.ExpectedIndicator + "\n", yaml);
            Assert.Equal(@case.Value, YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
        }
    }

    [Fact]
    public void StringStyle_Literal_KeepChompingRoundTripsBeforeAnotherKeyAndAtTheEndOfTheDocument()
    {
        var options = StringStyleOptions(ScalarStyle.Literal);

        var tail = YamlSerializer.Serialize(new TextContainer { Text = "a\n\n" }, options);
        Assert.Equal("Text: |+\n  a\n\nOther: null\n", tail);
        Assert.Equal("a\n\n", YamlSerializer.Deserialize<TextContainer>(tail, options)?.Text);

        var followed = YamlSerializer.Serialize(new TextContainer { Other = "a\n\n" }, options);
        Assert.Equal("Text: null\nOther: |+\n  a\n\n", followed);
        Assert.Equal("a\n\n", YamlSerializer.Deserialize<TextContainer>(followed, options)?.Other);
    }

    [Fact]
    public void StringStyle_Literal_WithLeadingBlank_WritesAnIndentationIndicator()
    {
        var options = StringStyleOptions(ScalarStyle.Literal);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "  indented\nplain" }, options);

        Assert.Equal("Text: |2-\n    indented\n  plain\nOther: null\n", yaml);
        Assert.Equal("  indented\nplain", YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
    }

    [Fact]
    public void StringStyle_Literal_KeepsMoreIndentedLinesAndBlankLines()
    {
        var options = StringStyleOptions(ScalarStyle.Literal);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "if x:\n  y\n\nz" }, options);

        Assert.Equal("Text: |-\n  if x:\n    y\n\n  z\nOther: null\n", yaml);
        Assert.Equal("if x:\n  y\n\nz", YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
    }

    [Fact]
    public void StringStyle_Literal_WithValueThatWouldNotRoundTrip_FallsBackToTheAutomaticStyle()
    {
        // An empty value, a blank at the end of a line, a carriage return, a control character, and a line that
        // starts with a tab all lose information when they are written as a block scalar.
        var cases = new[] { "", "a \nb", "a\nb ", "a\r\nb", "a\n\u0001", "a\n\tb" };

        foreach (var value in cases)
        {
            var options = StringStyleOptions(ScalarStyle.Literal);
            var yaml = YamlSerializer.Serialize(new TextContainer { Text = value }, options);

            Assert.DoesNotContain("Text: |", yaml);
            Assert.Equal(value, YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
        }
    }

    [Fact]
    public void StringStyle_Literal_InSequenceItemsAndNestedMappings_RoundTrips()
    {
        var options = StringStyleOptions(ScalarStyle.Literal);
        var yaml = YamlSerializer.Serialize(new StringsContainer { Items = ["a\nb", "c"], Nested = new TextContainer { Text = "d\ne" } }, options);

        Assert.Equal("Items:\n  - |-\n    a\n    b\n  - |-\n    c\nNested:\n  Text: |-\n    d\n    e\n  Other: null\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<StringsContainer>(yaml, options);
        Assert.Equal(["a\nb", "c"], roundTrip?.Items);
        Assert.Equal("d\ne", roundTrip?.Nested?.Text);
    }

    [Fact]
    public void StringStyle_Literal_WithIndentSizeGreaterThanTwo_IndentsTheContent()
    {
        var options = StringStyleOptions(ScalarStyle.Literal) with { IndentSize = 4 };
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "a\nb" }, options);

        Assert.Equal("Text: |-\n    a\n    b\nOther: null\n", yaml);
        Assert.Equal("a\nb", YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
    }

    [Fact]
    public void StringStyle_Folded_WritesBlankLinesForTheLineBreaksAndRoundTrips()
    {
        var options = StringStyleOptions(ScalarStyle.Folded);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "a\nb\n\nc" }, options);

        Assert.Equal("Text: >-\n  a\n\n  b\n\n\n  c\nOther: null\n", yaml);
        Assert.Equal("a\nb\n\nc", YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
    }

    [Fact]
    public void StringStyle_Folded_WithAMoreIndentedLine_FallsBackToTheAutomaticStyle()
    {
        // Folding stops around a more indented line, which reads it back literally.
        var options = StringStyleOptions(ScalarStyle.Folded);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "a\n  b" }, options);

        Assert.Equal("Text: \"a\\n  b\"\nOther: null\n", yaml);
        Assert.Equal("a\n  b", YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
    }

    [Fact]
    public void StringStyle_SingleQuoted_DoublesTheEmbeddedQuotes()
    {
        var options = StringStyleOptions(ScalarStyle.SingleQuoted);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "it's #1", Other = "plain" }, options);

        Assert.Equal("Text: 'it''s #1'\nOther: 'plain'\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<TextContainer>(yaml, options);
        Assert.Equal("it's #1", roundTrip?.Text);
        Assert.Equal("plain", roundTrip?.Other);
    }

    [Fact]
    public void StringStyle_SingleQuoted_WithALineBreak_FallsBackToTheAutomaticStyle()
    {
        var options = StringStyleOptions(ScalarStyle.SingleQuoted);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "a\nb" }, options);

        Assert.Equal("Text: \"a\\nb\"\nOther: null\n", yaml);
        Assert.Equal("a\nb", YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
    }

    [Fact]
    public void StringStyle_DoubleQuoted_QuotesEveryStringValue()
    {
        var options = StringStyleOptions(ScalarStyle.DoubleQuoted);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "plain", Other = "a\nb" }, options);

        Assert.Equal("Text: \"plain\"\nOther: \"a\\nb\"\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<TextContainer>(yaml, options);
        Assert.Equal("plain", roundTrip?.Text);
        Assert.Equal("a\nb", roundTrip?.Other);
    }

    [Fact]
    public void StringStyle_Plain_LeavesAnAmbiguousScalarUnquoted()
    {
        var options = StringStyleOptions(ScalarStyle.Plain);
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "yes", Other = "a: b" }, options);

        // "a: b" cannot be written plain, so it keeps the automatic style.
        Assert.Equal("Text: yes\nOther: \"a: b\"\n", yaml);
    }

    [Fact]
    public void StringStyle_IsIgnoredForMappingKeysAndNonStringScalars()
    {
        var options = StringStyleOptions(ScalarStyle.Literal);
        var yaml = YamlSerializer.Serialize(new KeyedContainer { Map = new Dictionary<string, int>(StringComparer.Ordinal) { ["key"] = 1 }, Count = 2 }, options);

        Assert.Equal("Map:\n  key: 1\nCount: 2\n", yaml);
    }

    [Fact]
    public void StringStyle_WithoutIndentation_IsIgnoredForBlockStyles()
    {
        var options = StringStyleOptions(ScalarStyle.Literal) with { WriteIndented = false };
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "a\nb", Other = "c" }, options);

        Assert.Equal("{Text: \"a\\nb\", Other: c}\n", yaml);
        Assert.Equal("a\nb", YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
    }

    [Fact]
    public void StringStyleAttribute_OverridesTheStyleForTheAttributedMember()
    {
        var yaml = YamlSerializer.Serialize(new ScriptContainer { Script = "echo one\necho two", Description = "a\nb" });

        Assert.Equal("Script: |-\n  echo one\n  echo two\nDescription: \"a\\nb\"\nSteps: null\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<ScriptContainer>(yaml);
        Assert.Equal("echo one\necho two", roundTrip?.Script);
        Assert.Equal("a\nb", roundTrip?.Description);
    }

    [Fact]
    public void StringStyleAttribute_AppliesToTheStringsBelowTheAttributedMember()
    {
        var yaml = YamlSerializer.Serialize(new ScriptContainer { Steps = ["a\nb"] });

        Assert.Equal("Script: null\nDescription: null\nSteps:\n  - |-\n    a\n    b\n", yaml);
        Assert.Equal(["a\nb"], YamlSerializer.Deserialize<ScriptContainer>(yaml)?.Steps);
    }

    [Fact]
    public void PushStringStyle_RestoresThePreviousStyleWhenDisposed()
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);

        writer.WriteStartMapping();
        writer.WritePropertyName("a");
        using (writer.PushStringStyle(ScalarStyle.Literal))
        {
            writer.WriteString("x\ny");
        }

        writer.WritePropertyName("b");
        writer.WriteString("x\ny");
        writer.WriteEndMapping();

        Assert.Equal("a: |-\n  x\n  y\nb: \"x\\ny\"", buffer.ToString());
    }

    [Fact]
    public void FlowStyle_QuotesAQuestionMarkThatWouldEndThePlainScalar()
    {
        // Inside a flow collection a '?' ends a plain scalar wherever it appears, so it has to be quoted.
        var cases = new (string Value, string ExpectedYaml)[]
        {
            ("?b", "{Text: \"?b\", Other: null}\n"),
            ("a?", "{Text: \"a?\", Other: null}\n"),
            ("a?b", "{Text: \"a?b\", Other: null}\n"),
            ("a? b", "{Text: \"a? b\", Other: null}\n"),
        };

        foreach (var @case in cases)
        {
            var options = new YamlSerializerOptions { WriteIndented = false };
            var yaml = YamlSerializer.Serialize(new TextContainer { Text = @case.Value }, options);

            Assert.Equal(@case.ExpectedYaml, yaml);
            Assert.Equal(@case.Value, YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
        }
    }

    [Fact]
    public void BlockStyle_LeavesAQuestionMarkUnquoted()
    {
        // A '?' only ends a plain scalar in the flow context, so block output keeps it plain.
        var yaml = YamlSerializer.Serialize(new TextContainer { Text = "why?", Other = "a?b" });

        Assert.Equal("Text: why?\nOther: a?b\n", yaml);

        var roundTrip = YamlSerializer.Deserialize<TextContainer>(yaml);
        Assert.Equal("why?", roundTrip?.Text);
        Assert.Equal("a?b", roundTrip?.Other);
    }

    [Fact]
    public void FlowStyle_QuotesTheOtherFlowIndicators()
    {
        var options = new YamlSerializerOptions { WriteIndented = false };
        var value = new StringsContainer { Items = ["a,b", "a[b", "a]b", "a{b", "a}b", "a?b"] };
        var yaml = YamlSerializer.Serialize(value, options);

        Assert.Equal("{Items: [\"a,b\", \"a[b\", \"a]b\", \"a{b\", \"a}b\", \"a?b\"], Nested: null}\n", yaml);
        Assert.Equal(value.Items, YamlSerializer.Deserialize<StringsContainer>(yaml, options)?.Items);
    }

    [Fact]
    public void UnicodeLineSeparators_AreEscapedAndRoundTrip()
    {
        // U+0085, U+2028, and U+2029 are line breaks to a YAML reader even though they are not control characters.
        var cases = new (string Value, string ExpectedYaml)[]
        {
            ("a\u0085b", "Text: \"a\\u0085b\"\nOther: null\n"),
            ("a\u2028b", "Text: \"a\\u2028b\"\nOther: null\n"),
            ("a\u2029b", "Text: \"a\\u2029b\"\nOther: null\n"),
        };

        foreach (var @case in cases)
        {
            var yaml = YamlSerializer.Serialize(new TextContainer { Text = @case.Value });

            Assert.Equal(@case.ExpectedYaml, yaml);
            Assert.Equal(@case.Value, YamlSerializer.Deserialize<TextContainer>(yaml)?.Text);
        }
    }

    [Fact]
    public void UnicodeLineSeparators_AreRejectedByTheVerbatimStringStyles()
    {
        // A block, single-quoted, or plain scalar writes its content verbatim, so these would come back as breaks.
        foreach (var style in new[] { ScalarStyle.Literal, ScalarStyle.Folded, ScalarStyle.SingleQuoted, ScalarStyle.Plain })
        {
            foreach (var value in new[] { "a\u0085b", "a\u2028b", "a\u2029b" })
            {
                var options = StringStyleOptions(style);
                var yaml = YamlSerializer.Serialize(new TextContainer { Text = value }, options);

                Assert.StartsWith("Text: \"", yaml);
                Assert.Equal(value, YamlSerializer.Deserialize<TextContainer>(yaml, options)?.Text);
            }
        }
    }

    [Theory]
    [InlineData(ScalarStyle.Any)]
    [InlineData(ScalarStyle.Plain)]
    [InlineData(ScalarStyle.SingleQuoted)]
    [InlineData(ScalarStyle.DoubleQuoted)]
    [InlineData(ScalarStyle.Literal)]
    [InlineData(ScalarStyle.Folded)]
    public void StringStyles_PreserveWhitespaceAcrossRootSequenceAndMappingPositions(ScalarStyle style)
    {
        string[] values = ["", " ", "\t", "\n", "\n\n", "text", "text\n", "text\n\n", "text\n\n\n", "\ntext", "\n\ntext\n", " leading\ntext", "text\n indented\nlast", "text\n\nlast", "text \nlast", "text\n \nlast", "text\t\nlast", "\ttext\nlast", "text\n\tlast", "first\rsecond", "first\r\nsecond", "first\nsecond\r\n"];

        foreach (var writeIndented in new[] { true, false })
        {
            var options = StringStyleOptions(style) with { WriteIndented = writeIndented };
            foreach (var value in values)
            {
                Assert.Equal(value, YamlSerializer.Deserialize<string>(YamlSerializer.Serialize(value, options), options));

                var sequence = new[] { value, "sentinel", value };
                Assert.Equal(sequence, YamlSerializer.Deserialize<string[]>(YamlSerializer.Serialize(sequence, options), options));

                var mapping = new Dictionary<string, string>(StringComparer.Ordinal) { [value] = value, ["sentinel"] = "last" };
                var result = YamlSerializer.Deserialize<Dictionary<string, string>>(YamlSerializer.Serialize(mapping, options), options);
                Assert.NotNull(result);
                Assert.HasCount(2, result);
                Assert.Equal(value, result[value]);
                Assert.Equal("last", result["sentinel"]);
            }
        }
    }

    [Theory]
    [InlineData(ScalarStyle.Any)]
    [InlineData(ScalarStyle.Plain)]
    [InlineData(ScalarStyle.SingleQuoted)]
    [InlineData(ScalarStyle.DoubleQuoted)]
    [InlineData(ScalarStyle.Literal)]
    [InlineData(ScalarStyle.Folded)]
    public void StringStyles_EscapeNonPrintableCharactersAndByteOrderMarks(ScalarStyle style)
    {
        string[] values = ["\0", "\u0001", "\u001F", "\u007F", "\u009F", "\uFFFE", "\uFFFF", "\uFEFF"];
        foreach (var value in values)
        {
            var options = StringStyleOptions(style);
            foreach (var text in new[] { value, "before" + value + "after\nlast" })
            {
                var yaml = YamlSerializer.Serialize(text, options);
                Assert.DoesNotContain(value, yaml);
                Assert.Equal(text, YamlSerializer.Deserialize<string>(yaml, options));
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MappingKeysAndValues_EscapeNonPrintableCharactersAndByteOrderMarks(bool writeIndented)
    {
        var options = new YamlSerializerOptions { WriteIndented = writeIndented };
        foreach (var value in new[] { "\uFEFF", "\uFFFE", "\uFFFF", "\u007F", "\u009F" })
        {
            var mapping = new Dictionary<string, string>(StringComparer.Ordinal) { [value] = "before" + value + "after" };
            var yaml = YamlSerializer.Serialize(mapping, options);
            Assert.DoesNotContain(value, yaml);
            var result = YamlSerializer.Deserialize<Dictionary<string, string>>(yaml, options);
            Assert.NotNull(result);
            Assert.Equal(new KeyValuePair<string, string>(value, "before" + value + "after"), Assert.Single(result));
        }
    }

    [Fact]
    public void NonAsciiStrings_OnlyEscapeTheCharactersThatNeedIt()
    {
        // The run of characters before and after each one is ASCII or not, and has various lengths
        foreach (var run in new[] { "", "é", "日本", "a", "abc é", "é abcdefghijklmnopqrstuvwxyz ", "👨\u200D👩 ", "abcdefghijklmnopqrstuvwxyz日本語日本語日本語" })
        {
            for (var c = 0x80; c <= 0xFFFF; c = c is 0x2FF ? 0x1FF0 : c is 0x20FF ? 0xD7F0 : c is 0xD7FF ? 0xE000 : c is 0xE00F ? 0xFE00 : c + 1)
            {
                var isEscaped = c is < 0xA0 or 0x2028 or 0x2029 or 0xFEFF or 0xFFFE or 0xFFFF;
                var text = "a: " + run + (char)c + run;
                var expected = "\"a: " + run + (isEscaped ? "\\u" + c.ToString("X4", CultureInfo.InvariantCulture) : ((char)c).ToString()) + run + "\"\n";
                Assert.Equal(expected, YamlSerializer.Serialize(text));

                // Without the indicator, the string is plain when it needs no escape
                text = "z" + run + (char)c + run + "z";
                var isPlain = !isEscaped && !run.Contains('\u200D', StringComparison.Ordinal);
                Assert.Equal(isPlain, YamlSerializer.Serialize(text) == text + "\n");
            }
        }
    }

    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDBFF)]
    [InlineData(0xDC00)]
    [InlineData(0xDFFF)]
    public void StringStyles_UnpairedSurrogates_RejectInvalidUnicode(int codePoint)
    {
        var character = ((char)codePoint).ToString();
        foreach (var value in new[] { character, "before" + character + "after", character + "\n" })
        {
            foreach (var style in new[] { ScalarStyle.Any, ScalarStyle.Plain, ScalarStyle.SingleQuoted, ScalarStyle.DoubleQuoted, ScalarStyle.Literal, ScalarStyle.Folded })
            {
                Assert.Throws<YamlException>(() => YamlSerializer.Serialize(value, StringStyleOptions(style)));
            }
        }
    }

    [Theory]
    [InlineData(ScalarStyle.Any)]
    [InlineData(ScalarStyle.Plain)]
    [InlineData(ScalarStyle.SingleQuoted)]
    [InlineData(ScalarStyle.DoubleQuoted)]
    [InlineData(ScalarStyle.Literal)]
    [InlineData(ScalarStyle.Folded)]
    public void StringStyles_SupplementaryUnicode_PreservesSurrogatePairs(ScalarStyle style)
    {
        foreach (var value in new[] { "\U00010000", "\U0010FFFF", "\U0001F600", "before\U0001F600after\nlast", "\U00010000\U0010FFFF" })
        {
            var options = StringStyleOptions(style);
            Assert.Equal(value, YamlSerializer.Deserialize<string>(YamlSerializer.Serialize(value, options), options));
        }
    }

    [Theory]
    [InlineData(1023, false)]
    [InlineData(1024, false)]
    [InlineData(1025, false)]
    [InlineData(1023, true)]
    [InlineData(1024, true)]
    [InlineData(1025, true)]
    public void MappingKeys_UseExplicitKeysBeyondTheImplicitKeyLengthLimit(int representationLength, bool escaped)
    {
        var key = escaped ? new string('a', representationLength - 4) + "\t" : new string('a', representationLength);
        var value = new Dictionary<string, string>(StringComparer.Ordinal) { [key] = "value", ["next"] = "sentinel" };

        foreach (var writeIndented in new[] { true, false })
        {
            var options = new YamlSerializerOptions { WriteIndented = writeIndented };
            var yaml = YamlSerializer.Serialize(value, options);
            if (representationLength > 1024)
            {
                Assert.Contains("? ", yaml);
            }
            else
            {
                Assert.DoesNotContain("? ", yaml);
            }

            var result = YamlSerializer.Deserialize<Dictionary<string, string>>(yaml, options);
            Assert.NotNull(result);
            Assert.HasCount(2, result);
            Assert.Equal("value", result[key]);
            Assert.Equal("sentinel", result["next"]);

            var sequenceYaml = YamlSerializer.Serialize(new[] { value }, options);
            var sequence = YamlSerializer.Deserialize<Dictionary<string, string>[]>(sequenceYaml, options);
            Assert.NotNull(sequence);
            var item = Assert.Single(sequence);
            Assert.HasCount(2, item);
            Assert.Equal("value", item[key]);
            Assert.Equal("sentinel", item["next"]);
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("Null")]
    [InlineData("NULL")]
    [InlineData("~")]
    public void WriteScalar_TextReadAsNull_IsQuoted(string value)
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);
        writer.WriteStartSequence();
        writer.WriteScalar(value);
        writer.WriteScalar(value.AsSpan());
        writer.WriteNullValue();
        writer.WriteStartMapping();
        writer.WritePropertyName(value);
        writer.WriteScalar("true");
        writer.WriteEndMapping();
        writer.WriteEndSequence();

        Assert.Equal($"- \"{value}\"\n- \"{value}\"\n- null\n- \"{value}\": true", buffer.ToString());
    }

    [Fact]
    public void WriteScalar_FormattableValueLongerThanTheFormattingBuffer_IsWritten()
    {
        var value = System.Numerics.BigInteger.Pow(10, 100);
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);

        writer.WriteScalar(value);

        Assert.Equal("1" + new string('0', 100), buffer.ToString());
    }

    [Fact]
    public void WriteDictionaryKey_WritesKeysLikeTheDictionaryConverters()
    {
        var writer = CreateWriter(new YamlSerializerOptions { DictionaryKeyPolicy = YamlNamingPolicy.CamelCase }, out var buffer);
        writer.WriteStartMapping();
        writer.WriteDictionaryKey("MyKey");
        writer.WriteScalar(1);
        writer.WriteDictionaryKey("123");
        writer.WriteScalar(2);
        writer.WriteDictionaryKey(123);
        writer.WriteScalar(3);
        writer.WriteDictionaryKey(double.PositiveInfinity);
        writer.WriteScalar(4);
        writer.WriteDictionaryKey(DayOfWeek.Monday);
        writer.WriteScalar(5);
        writer.WriteEndMapping();

        Assert.Equal("myKey: 1\n\"123\": 2\n123: 3\n.inf: 4\nMonday: 5", buffer.ToString());
    }

    // The shortcuts of the writer, which skip the parsers for most texts, give the result of the parsers: a text is quoted
    // when it reads as a boolean, a number, a value of the schema, or a name of .NET for a floating-point value
    [Fact]
    public void ReadsAsBooleanOrNumber_MatchesTheParsers()
    {
        var texts = new List<string>
        {
            "0", "-1", "+1", "007", "1.5", ".5", "1e5", "1E+5", "-.5e3", "0x1F", "0o17", "0b101", "0xZZ", "1_000", "_1", "1 _", " 1", "1 ",
            "\t2\n", ".inf", "-.INF", ".NaN", "NaN", "nan", "-NaN", "+Infinity", "-infinity", " Infinity ", "INFINITY", "Inf", "-Inf", "~",
            "true", " true", "FALSE ", "yes", "250m", "768Mi", "--port=8080", "3.18.7", "2001-12-14", "2001-12-14t21:59:43.10-05:00",
            "12:30", "1,000", "0.5%", "oscar", "TCP", "tango", "name", "a b", "1 2", "<<", "<", "1e", "e1", "0x", "-", "∞", "-∞",
            "\u00a0NaN", "NaN\u00a0", "\u2003Infinity", "\u000BNaN\u000C", "+nan", "- NaN", "NaN NaN", "Infinityx", "1.\0", "1 \0\0", "-.inf\0", "NaN\0", "true\0", "2001-12-14\0",
        };

        // Every text of up to three characters that starts like a number, from the characters of the numbers and others
        const string Starts = "019+-._~ ";
        const string Characters = "019+-._eExobfinyaINTm:% \0";
        foreach (var first in Starts)
        {
            texts.Add(first.ToString());
            foreach (var second in Characters)
            {
                texts.Add(string.Concat(first, second));
                foreach (var third in Characters)
                {
                    texts.Add(string.Concat(first, second, third));
                }
            }
        }

        foreach (var schema in new[] { YamlSchemaKind.Core, YamlSchemaKind.Json, YamlSchemaKind.Extended, YamlSchemaKind.Failsafe })
        {
            var writer = CreateWriter(new YamlSerializerOptions { Schema = schema }, out _);
            foreach (var text in texts)
            {
                var expected = !YamlScalar.IsNull(text) &&
                    (YamlScalar.TryParseBool(text, out _) ||
                     YamlScalar.TryParseInt64(text, out _) ||
                     YamlScalar.TryParseDouble(text, out _) ||
                     YamlScalar.ResolvesToNonString(text, schema) ||
                     (char.IsAsciiLetter(text[^1]) && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)));
                Assert.Equal(expected, writer.ReadsAsBooleanOrNumber(text), $"{schema} '{text}'");
            }
        }
    }

    // The shortcut of the writer for keys, which skips the analysis of most keys, gives the style of the analysis
    [Fact]
    public void IsUnambiguousPlainKey_MatchesTheKeyStyle()
    {
        var keys = new List<string> { "name", "app.kubernetes.io/name", "a: b", "a #b", "a#b", "a:b", "a ", "a\t", "abc\n", "k" + new string('x', 1023), "k" + new string('x', 1024) };
        foreach (var first in KeyStarts)
        {
            keys.Add(first.ToString());
            foreach (var second in KeyCharacters)
            {
                keys.Add(string.Concat(first, second));
                foreach (var third in KeyCharacters)
                {
                    keys.Add(string.Concat(first, second, third));
                }
            }
        }

        foreach (var schema in new[] { YamlSchemaKind.Core, YamlSchemaKind.Json, YamlSchemaKind.Extended, YamlSchemaKind.Failsafe })
        {
            foreach (var writeIndented in new[] { true, false })
            {
                var writer = CreateWriter(new YamlSerializerOptions { Schema = schema, WriteIndented = writeIndented }, out _);
                foreach (var key in keys)
                {
                    if (writer.IsUnambiguousPlainKey(key))
                    {
                        Assert.True(writer.GetKeyStyle(key, ScalarStyle.Any) is ScalarStyle.Plain, $"{schema} indented={writeIndented} '{key}'");
                    }
                }
            }
        }

        Assert.True(CreateWriter(new YamlSerializerOptions(), out _).IsUnambiguousPlainKey("app.kubernetes.io/name"));
    }

    // WriteDictionaryPropertyName writes the text of WritePropertyName(ConvertDictionaryKey(key)), in every position of a
    // mapping, for every key of up to three characters
    [Fact]
    public void WriteDictionaryPropertyName_WritesTheTextOfWritePropertyName()
    {
        var keys = new List<string> { "name", "app.kubernetes.io/name", "MyKey", "---", "...", "<<", "null", "k" + new string('x', 1024) };
        foreach (var first in KeyStarts)
        {
            keys.Add(first.ToString());
            foreach (var second in KeyCharacters)
            {
                keys.Add(string.Concat(first, second));
                foreach (var third in KeyCharacters)
                {
                    keys.Add(string.Concat(first, second, third));
                }
            }
        }

        var scenarios = new Action<YamlWriter, Action<YamlWriter>>[]
        {
            (writer, key) => { writer.WriteStartMapping(); key(writer); writer.WriteString("v"); key(writer); writer.WriteScalar(1); writer.WriteEndMapping(); },
            (writer, key) => { writer.WriteStartSequence(); writer.WriteStartMapping(); key(writer); writer.WriteString("v"); key(writer); writer.WriteString("w"); writer.WriteEndMapping(); writer.WriteEndSequence(); },
            (writer, key) => { writer.WriteStartMapping(); writer.WritePropertyName("a"); writer.WriteStartMapping(); key(writer); writer.WriteNullValue(); writer.WriteEndMapping(); key(writer); writer.WriteString("v"); writer.WriteEndMapping(); },
            (writer, key) => { writer.WriteStartMapping(); writer.WriteTag("!t"); key(writer); writer.WriteString("v"); writer.WriteAnchor("a"); key(writer); writer.WriteString("w"); writer.WriteEndMapping(); },
            (writer, key) => { writer.WriteStartSequence(); writer.WriteStartSequence(); writer.WriteStartMapping(); key(writer); writer.WriteString("v"); writer.WriteEndMapping(); writer.WriteEndSequence(); writer.WriteEndSequence(); },
            (writer, key) => { writer.WriteStartMapping(); key(writer); key(writer); writer.WriteEndMapping(); },
        };

        var optionsList = new[]
        {
            new YamlSerializerOptions(),
            new YamlSerializerOptions { WriteIndented = false },
            new YamlSerializerOptions { DictionaryKeyPolicy = YamlNamingPolicy.CamelCase, IndentSize = 4, IndentBlockSequences = false },
            new YamlSerializerOptions { Schema = YamlSchemaKind.Json },
        };

        var count = 0;
        foreach (var options in optionsList)
        {
            foreach (var scenario in scenarios)
            {
                foreach (var key in keys)
                {
                    Assert.Equal(Write(writesEveryKeyInFull: true), Write(writesEveryKeyInFull: false));
                    count++;

                    string Write(bool writesEveryKeyInFull)
                    {
                        var builder = new StringBuilder();
                        var writer = new YamlWriter(builder, options) { WritesEveryDictionaryKeyInFull = writesEveryKeyInFull };
                        writer.UseBufferedOutput();
                        try
                        {
                            scenario(writer, w => w.WriteDictionaryPropertyName(key));
                            writer.CompleteBufferedOutput();
                        }
                        catch (InvalidOperationException exception)
                        {
                            writer.CompleteBufferedOutput();
                            return builder + "<" + exception.Message + ">";
                        }

                        return builder.ToString();
                    }
                }
            }
        }

        Assert.True(count > 10000, $"Only {count} texts were compared");
    }

    // The name of a YamlEncodedName is plain whatever its position in a block mapping when the analysis of the key says so
    [Fact]
    public void YamlEncodedName_IsPlainBlockKey_MatchesTheKeyStyle()
    {
        foreach (var key in GetTestKeys())
        {
            var name = new YamlEncodedName(key);
            if (name.IsPlainBlockKey)
            {
                foreach (var schema in new[] { YamlSchemaKind.Core, YamlSchemaKind.Extended, YamlSchemaKind.Failsafe })
                {
                    var writer = CreateWriter(new YamlSerializerOptions { Schema = schema }, out _);
                    Assert.True(writer.GetKeyStyle(key, ScalarStyle.Any) is ScalarStyle.Plain, $"{schema} '{key}'");
                }
            }
        }

        Assert.True(new YamlEncodedName("name").IsPlainBlockKey);
        Assert.True(new YamlEncodedName("true").IsPlainBlockKey);
        Assert.False(new YamlEncodedName("null").IsPlainBlockKey);
        Assert.False(new YamlEncodedName("--- a").IsPlainBlockKey);
    }

    // WritePropertyName(YamlEncodedName) and WriteString(YamlEncodedName, string) write the text of WritePropertyName(string)
    // and WriteString(string), in every position of a mapping, for every name and value of up to three characters
    [Fact]
    public void YamlEncodedName_WritesTheTextOfWritePropertyName()
    {
        var keys = GetTestKeys();
        var values = new[] { "v", "true", "1", "a b", "a: b", "-", "", "line\nbreak", "---", "\u00e9", "oscar", "no", "0", "30", "25%", "--port=8080", "/healthz", "http://+:8080", "\"q\"", "--- a", "... b", "C# 14", " lead", "trail ", "NaN", "\u00a0NaN", "<<", "~", "\ud800" };
        var scenarios = new Action<YamlWriter, YamlEncodedName, string?>[]
        {
            (writer, name, value) => { writer.WriteStartMapping(); writer.WriteString(name, value); writer.WritePropertyName(name); writer.WriteString(value); writer.WriteEndMapping(); },
            (writer, name, value) => { writer.WriteStartSequence(); writer.WriteStartMapping(); writer.WriteString(name, value); writer.WriteString(name, null); writer.WriteEndMapping(); writer.WriteEndSequence(); },
            (writer, name, value) => { writer.WriteStartMapping(); writer.WritePropertyName("a"); writer.WriteStartMapping(); writer.WriteString(name, value); writer.WriteEndMapping(); writer.WriteString(name, value); writer.WriteEndMapping(); },
            (writer, name, value) => { writer.WriteStartMapping(); writer.WriteTag("!t"); writer.WriteString(name, value); writer.WriteAnchor("a"); writer.WritePropertyName(name); writer.WriteNullValue(); writer.WriteEndMapping(); },
            (writer, name, value) => { writer.WriteStartMapping(); writer.WritePropertyName(name); writer.WriteString(name, value); writer.WriteEndMapping(); },
            (writer, name, value) => { writer.WriteStartSequence(); writer.WriteStartMapping(); writer.WriteScalar(name, 12); writer.WriteScalar(name, long.MinValue); writer.WriteScalar(name, value is null); writer.WriteEndMapping(); writer.WriteEndSequence(); },
            (writer, name, value) => { writer.WriteStartMapping(); writer.WriteScalar(name, -1); writer.WriteAnchor("a"); writer.WriteScalar(name, 1L); writer.WritePropertyName(name); writer.WriteScalar(name, true); writer.WriteEndMapping(); },
        };

        var optionsList = new[]
        {
            new YamlSerializerOptions(),
            new YamlSerializerOptions { WriteIndented = false },
            new YamlSerializerOptions { IndentSize = 4, IndentBlockSequences = false },
            new YamlSerializerOptions { Schema = YamlSchemaKind.Json },
            new YamlSerializerOptions { ScalarStylePreferences = new YamlScalarStylePreferences { PreferPlainStyle = false } },
            StringStyleOptions(ScalarStyle.SingleQuoted),
        };

        var count = 0;
        foreach (var key in keys)
        {
            var name = new YamlEncodedName(key);
            foreach (var options in optionsList)
            {
                foreach (var scenario in scenarios)
                {
                    foreach (var value in values)
                    {
                        Assert.Equal(Write(writesInFull: true), Write(writesInFull: false));
                        count++;

                        string Write(bool writesInFull)
                        {
                            var builder = new StringBuilder();
                            var writer = new YamlWriter(builder, options) { WritesEveryEncodedNameInFull = writesInFull };
                            writer.UseBufferedOutput();
                            try
                            {
                                scenario(writer, name, value);
                                writer.CompleteBufferedOutput();
                            }
                            catch (Exception exception) when (exception is InvalidOperationException or YamlException)
                            {
                                writer.CompleteBufferedOutput();
                                return builder + "<" + exception.Message + ">";
                            }

                            return builder.ToString();
                        }
                    }
                }
            }
        }

        Assert.True(count > 100_000, $"Only {count} texts were compared");
    }

    private static List<string> GetTestKeys()
    {
        var keys = new List<string> { "name", "app.kubernetes.io/name", "MyKey", "---", "...", "--- a", "<<", "null", "true", "123", "k" + new string('x', 1023), "k" + new string('x', 1024) };
        foreach (var first in KeyStarts)
        {
            keys.Add(first.ToString());
            foreach (var second in KeyCharacters)
            {
                keys.Add(string.Concat(first, second));
            }
        }

        foreach (var first in "-.<#:? ")
        {
            keys.Add(first.ToString());
            keys.Add(string.Concat(first, 'a'));
            keys.Add(string.Concat(first, ' '));
        }

        return keys;
    }

    // The keys of the tests of the key shortcuts: the letters that start the other values, and the indicators, separators and
    // other characters that can follow
    private const string KeyStarts = "aAzZnNtTfFyYoOiIeE";
    private const string KeyCharacters = "az09 \t\n:#-?,[]{}&*!|>'\"%@`<~._/\\\u0085\u00e9\ufeff";

    private static YamlSerializerOptions StringStyleOptions(ScalarStyle style)
        => new() { ScalarStylePreferences = new YamlScalarStylePreferences { StringStyle = style } };

    private static YamlWriter CreateWriter(YamlSerializerOptions options, out StringWriter buffer)
    {
        buffer = new StringWriter { NewLine = "\n" };
        return new YamlWriter(buffer, options);
    }

    private sealed class Outer
    {
        public Inner? Child { get; set; }

        public int Count { get; set; }
    }

    private sealed class Inner
    {
        public int Value { get; set; }
    }

    private sealed class Level1
    {
        public Level2? Level2 { get; set; }
    }

    private sealed class Level2
    {
        public Inner? Level3 { get; set; }
    }

    private sealed class ItemsContainer
    {
        public List<Item>? Items { get; set; }
    }

    private sealed class Item
    {
        public int A { get; set; }

        public int B { get; set; }
    }

    private sealed class RowsContainer
    {
        public List<List<int>>? Rows { get; set; }
    }

    private sealed class MapsContainer
    {
        public Dictionary<string, int>? Map { get; set; }

        public List<int>? List { get; set; }
    }

    private sealed class TextContainer
    {
        public string? Text { get; set; }

        public string? Other { get; set; }
    }

    private sealed class StringsContainer
    {
        public List<string>? Items { get; set; }

        public TextContainer? Nested { get; set; }
    }

    private sealed class KeyedContainer
    {
        public Dictionary<string, int>? Map { get; set; }

        public int Count { get; set; }
    }

    private sealed class ScriptContainer
    {
        [YamlStringStyle(ScalarStyle.Literal)]
        public string? Script { get; set; }

        public string? Description { get; set; }

        [YamlStringStyle(ScalarStyle.Literal)]
        public List<string>? Steps { get; set; }
    }

    private sealed class TagsContainer
    {
        public List<TaggedItem>? Items { get; set; }
    }

    private sealed class TaggedItem
    {
        public string? Name { get; set; }

        public List<string>? Tags { get; set; }
    }

    [Fact]
    public void RootScalar_QuotesDocumentMarkers()
    {
        var cases = new (string Value, string ExpectedYaml)[]
        {
            ("---", "\"---\""),
            ("--- hello", "\"--- hello\""),
            ("---\thello", "\"---\\thello\""),
            ("...", "\"...\""),
            ("... hello", "\"... hello\""),
            // A marker ends at the end of the line or at a separation character, so these are plain scalars.
            ("---hello", "---hello"),
            ("...hello", "...hello"),
            ("a --- b", "a --- b"),
        };

        foreach (var (value, expectedYaml) in cases)
        {
            Assert.Equal(expectedYaml + "\n", YamlSerializer.Serialize(value), value);
            Assert.Equal(value, YamlSerializer.Deserialize<string>(YamlSerializer.Serialize(value)), value);
        }
    }

    [Fact]
    public void RootScalar_QuotesDocumentMarkersWhenPlainStyleIsPreferred()
    {
        var options = new YamlSerializerOptions
        {
            ScalarStylePreferences = new YamlScalarStylePreferences { StringStyle = ScalarStyle.Plain },
        };

        foreach (var value in new[] { "---", "--- hello", "...", "... hello" })
        {
            var yaml = YamlSerializer.Serialize(value, options);
            Assert.Equal("\"" + value + "\"\n", yaml, value);
            Assert.Equal(value, YamlSerializer.Deserialize<string>(yaml, options), value);
        }
    }

    [Fact]
    public void MappingKey_QuotesDocumentMarkers()
    {
        var value = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["--- x"] = "v",
        };

        var yaml = YamlSerializer.Serialize(value, new YamlSerializerOptions { WriteIndented = true });

        Assert.Equal("\"--- x\": v\n", yaml);
        var roundTrip = YamlSerializer.Deserialize<Dictionary<string, string>>(yaml);
        Assert.NotNull(roundTrip);
        Assert.Equal("v", roundTrip["--- x"]);
    }

    [Fact]
    public void MappingKey_QuotesDocumentMarkersAtTheFirstColumn()
    {
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["... a"] = "v1",
            ["--- b"] = "v2",
            ["..."] = "v3",
            ["---"] = "v4",
            ["---c"] = "v5",
            ["nested"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["--- d"] = "v6",
                ["... e"] = "v7",
            },
        };

        var yaml = YamlSerializer.Serialize(value, new YamlSerializerOptions { WriteIndented = true });

        // An indented key cannot be read as a document marker, so the keys of the nested mapping stay plain.
        Assert.Equal("\"... a\": v1\n\"--- b\": v2\n\"...\": v3\n\"---\": v4\n---c: v5\nnested:\n  --- d: v6\n  ... e: v7\n", yaml);
        var roundTrip = YamlSerializer.Deserialize<Dictionary<string, object?>>(yaml);
        Assert.NotNull(roundTrip);
        Assert.Equal(["... a", "--- b", "...", "---", "---c", "nested"], roundTrip.Keys);
        var nested = Assert.IsType<Dictionary<object, object?>>(roundTrip["nested"]);
        Assert.Equal("v6", nested["--- d"]);
        Assert.Equal("v7", nested["... e"]);
    }

    [Fact]
    public void MappingKey_QuotesDocumentMarkersAfterTheAnchorOfTheMapping()
    {
        var value = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["--- a"] = "v1",
            ["... b"] = "v2",
        };

        var options = new YamlSerializerOptions { WriteIndented = true, ReferenceHandling = YamlReferenceHandling.Preserve };
        var yaml = YamlSerializer.Serialize(value, options);

        Assert.Equal("&id001\n\"--- a\": v1\n\"... b\": v2\n", yaml);
        var roundTrip = YamlSerializer.Deserialize<Dictionary<string, string>>(yaml, options);
        Assert.NotNull(roundTrip);
        Assert.Equal("v1", roundTrip["--- a"]);
        Assert.Equal("v2", roundTrip["... b"]);
    }

    [Fact]
    public void MappingKey_QuotesTheMergeKey()
    {
        var value = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["<<"] = "hello",
        };

        var yaml = YamlSerializer.Serialize(value, new YamlSerializerOptions { WriteIndented = true });

        Assert.Equal("\"<<\": hello\n", yaml);
        var roundTrip = YamlSerializer.Deserialize<Dictionary<string, string>>(yaml);
        Assert.NotNull(roundTrip);
        Assert.Equal("hello", roundTrip["<<"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RootEmptyCollection_WithNodeProperties_SeparatesThemFromTheCollection(bool isMapping)
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);
        writer.WriteAnchor("a");
        writer.WriteTag("!t");
        if (isMapping)
        {
            writer.WriteStartMapping();
            writer.WriteEndMapping();
        }
        else
        {
            writer.WriteStartSequence();
            writer.WriteEndSequence();
        }

        Assert.Equal(isMapping ? "&a !t {}" : "&a !t []", buffer.ToString());
    }

    [Theory]
    [InlineData("x\nadmin: true\nz")]
    [InlineData("x\n")]
    [InlineData("x y")]
    [InlineData("x]")]
    [InlineData("x\u0001")]
    public void WriteAnchorAndWriteAlias_InvalidName_Throws(string name)
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);
        Assert.Throws<ArgumentException>(() => writer.WriteAnchor(name));
        Assert.Throws<ArgumentException>(() => writer.WriteAlias(name));
        writer.WriteScalar("a");

        Assert.Equal("a", buffer.ToString());
    }

    [Theory]
    [InlineData("a:b")]
    [InlineData("日本🚀")]
    [InlineData("a#!*&")]
    public void WriteAnchorAndWriteAlias_ValidName_CanBeRead(string name)
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);
        writer.WriteStartSequence();
        writer.WriteAnchor(name);
        writer.WriteScalar("a");
        writer.WriteAlias(name);
        writer.WriteEndSequence();

        using var document = YamlDocument.Parse(buffer.ToString());
        Assert.Equal(name, document.Root[0].Anchor);
        Assert.Equal("a", document.Root[1].ResolveAlias().GetString());
    }

    [Theory]
    [InlineData("!t\nadmin: true")]
    [InlineData("!t ")]
    [InlineData("!t x")]
    [InlineData("!a,b")]
    [InlineData("!a!b!c")]
    [InlineData("!a!")]
    [InlineData("!!")]
    [InlineData("!%4")]
    [InlineData("!%FF")]
    [InlineData("!é")]
    [InlineData("!<>")]
    [InlineData("!<!>")]
    [InlineData("!<%21>")]
    [InlineData("!<%21a>")]
    [InlineData("!<tag:a")]
    [InlineData("!<tag:a>b>")]
    [InlineData("!<a b>")]
    [InlineData("!<a>")]
    [InlineData("dog")]
    [InlineData("tag:yaml.org,2002:str")]
    public void WriteTag_InvalidTag_Throws(string tag)
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);
        Assert.Throws<ArgumentException>(() => writer.WriteTag(tag));
        writer.WriteScalar("a");

        Assert.Equal("a", buffer.ToString());
    }

    [Theory]
    [InlineData("!", "!")]
    [InlineData("!dog", "!dog")]
    [InlineData("!a%21b%20%C3%A9", "!a!b é")]
    [InlineData("!!str", "tag:yaml.org,2002:str")]
    [InlineData("!<tag:example.com,2000:a[1]>", "tag:example.com,2000:a[1]")]
    [InlineData("!<!local>", "!local")]
    [InlineData("!<%74ag:x>", "tag:x")]
    public void WriteTag_ValidTag_CanBeRead(string tag, string expected)
    {
        var writer = CreateWriter(new YamlSerializerOptions(), out var buffer);
        writer.WriteTag(tag);
        writer.WriteScalar("a");

        Assert.Equal(tag + " a", buffer.ToString());
        using var document = YamlDocument.Parse(buffer.ToString());
        Assert.Equal(expected, document.Root.Tag);
    }

    [Fact]
    public void RootEmptyCollection_WithReferenceHandling_RoundTrips()
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };

        var yaml = YamlSerializer.Serialize(new List<int>(), options);

        Assert.Equal("&id001 []\n", yaml);
        Assert.Empty(YamlSerializer.Deserialize<List<int>>(yaml, options)!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NodePropertiesBeforePropertyName_ApplyToTheKey(bool writeIndented)
    {
        var writer = CreateWriter(new YamlSerializerOptions { WriteIndented = writeIndented }, out var buffer);
        writer.WriteStartMapping();
        writer.WriteAnchor("k");
        writer.WriteTag("!t");
        writer.WritePropertyName("key");
        writer.WriteScalar("value");
        writer.WritePropertyName("other");
        writer.WriteAlias("k");
        writer.WriteEndMapping();

        Assert.Equal(writeIndented ? "&k !t key: value\nother: *k" : "{&k !t key: value, other: *k}", buffer.ToString());
    }

    // The serializer buffers the text, which writes the keys it already wrote plain in one copy: the text is the same as
    // the one of a writer that writes the text as it comes
    [Theory]
    [InlineData(YamlSequenceItemStyle.Compact, false)]
    [InlineData(YamlSequenceItemStyle.Expanded, false)]
    [InlineData(YamlSequenceItemStyle.Compact, true)]
    [InlineData(YamlSequenceItemStyle.Expanded, true)]
    public void RepeatedPropertyNames_BufferedAndUnbufferedWritersWriteTheSameText(YamlSequenceItemStyle mappingStyle, bool indentBlockSequences)
    {
        YamlSerializerOptions CreateOptions(IReadOnlyList<YamlConverter> converters) => new() { BlockSequenceMappingStyle = mappingStyle, IndentBlockSequences = indentBlockSequences, Converters = converters };
        var buffered = YamlSerializer.Serialize(new RepeatedKeys(), CreateOptions([new RepeatedKeysConverter()]));

        var writer = CreateWriter(CreateOptions([]), out var unbuffered);
        RepeatedKeysConverter.WriteKeys(writer);

        Assert.Equal(unbuffered + "\n", buffered);
        Assert.Contains("? " + new string('k', 1100), buffered, StringComparison.Ordinal);
        Assert.Contains("  --- marker: 4", buffered, StringComparison.Ordinal);
        Assert.Contains("\n\"--- marker\": 5", buffered, StringComparison.Ordinal);
    }

    private sealed class RepeatedKeys;

    private sealed class RepeatedKeysConverter : YamlConverter<RepeatedKeys>
    {
        private static readonly string[] Anchors = ["a0", "a1", "a2"];

        public override RepeatedKeys? Read(YamlReader reader) => throw new NotSupportedException();

        public override void Write(YamlWriter writer, RepeatedKeys value) => WriteKeys(writer);

        public static void WriteKeys(YamlWriter writer)
        {
            var longName = new string('k', 1100);
            writer.WriteStartMapping();
            writer.WritePropertyName("first");
            writer.WriteScalar(0);
            writer.WritePropertyName("name");
            writer.WriteScalar(1);
            writer.WritePropertyName("list");
            writer.WriteStartSequence();
            for (var i = 0; i < 3; i++)
            {
                writer.WriteStartMapping();
                writer.WritePropertyName("name");
                writer.WriteScalar(i);
                writer.WritePropertyName("child");
                writer.WriteStartMapping();
                writer.WritePropertyName("name");
                writer.WriteString("value");
                writer.WritePropertyName("items");
                writer.WriteStartSequence();
                writer.WriteStartMapping();
                writer.WritePropertyName("name");
                writer.WriteScalar(true);
                writer.WriteEndMapping();
                writer.WriteEndSequence();
                writer.WriteAnchor(Anchors[i]);
                writer.WritePropertyName("name");
                writer.WriteScalar(2);
                writer.WriteEndMapping();
                writer.WritePropertyName(longName);
                writer.WriteScalar(3);
                writer.WritePropertyName("--- marker");
                writer.WriteScalar(4);
                writer.WriteEndMapping();
            }

            writer.WriteEndSequence();

            // At the first column, a name that starts with a document marker is quoted
            writer.WritePropertyName("--- marker");
            writer.WriteScalar(5);
            writer.WritePropertyName("child");
            writer.WriteScalar(6);
            writer.WriteEndMapping();
        }
    }

    [Theory]
    [InlineData("~")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("42")]
    [InlineData("1.5")]
    public void PlainStringStyle_AmbiguousString_IsQuotedAndRoundTrips(string value)
    {
        var options = new YamlSerializerOptions { ScalarStylePreferences = new YamlScalarStylePreferences { StringStyle = ScalarStyle.Plain } };

        var yaml = YamlSerializer.Serialize(new Dictionary<string, object> { ["value"] = value }, options);

        Assert.Equal($"value: \"{value}\"\n", yaml);
        Assert.Equal(value, YamlSerializer.Deserialize<Dictionary<string, object>>(yaml, options)!["value"]);
    }
}
