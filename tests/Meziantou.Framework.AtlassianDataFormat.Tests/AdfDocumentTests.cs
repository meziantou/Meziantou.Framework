using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.AtlassianDataFormat.Tests;

public sealed class AdfDocumentTests
{
    private const string SampleJson = """
        {
          "version": 1,
          "type": "doc",
          "content": [
            {
              "type": "heading",
              "attrs": { "level": 2 },
              "content": [ { "type": "text", "text": "Title" } ]
            },
            {
              "type": "paragraph",
              "content": [
                { "type": "text", "text": "Hello " },
                { "type": "text", "text": "world", "marks": [ { "type": "strong" } ] }
              ]
            }
          ]
        }
        """;

    [Fact]
    public void ReadmeExample_ObjectModel()
    {
        #region AdfDocument_ObjectModel
        var json = """
            {
              "version": 1,
              "type": "doc",
              "content": [
                { "type": "heading", "attrs": { "level": 1 }, "content": [ { "type": "text", "text": "Title" } ] },
                { "type": "paragraph", "content": [ { "type": "text", "text": "Hello " }, { "type": "mention", "attrs": { "id": "123", "text": "@Alex" } } ] }
              ]
            }
            """;

        var document = AdfDocument.Parse(json);

        var mentionIds = document.Descendants().OfType<AdfMention>().Select(mention => mention.Id).ToList();
        Assert.Equal(["123"], mentionIds);

        var heading = (AdfHeading)document.Content[0];
        Assert.Equal(1, heading.Level);

        var markdown = document.ToMarkdown();
        Assert.Equal("# Title\n\nHello @Alex", markdown);

        var roundTripped = document.ToJsonString();
        Assert.Equal(AdfDocument.Parse(roundTripped).ToMarkdown(), markdown);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Build()
    {
        #region AdfDocument_Build
        var document = new AdfDocument
        {
            Content =
            [
                new AdfHeading { Level = 1, Content = [new AdfText { Text = "Title" }] },
                new AdfParagraph { Content = [new AdfText { Text = "Hello", Marks = [new AdfStrongMark()] }] },
            ],
        };

        var json = document.ToJsonString();
        Assert.Equal("""{"version":1,"type":"doc","content":[{"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Title"}]},{"type":"paragraph","content":[{"type":"text","text":"Hello","marks":[{"type":"strong"}]}]}]}""", json);
        #endregion
    }

    [Fact]
    public void Documentation_FindLinks()
    {
        #region AdfDocument_FindLinks
        var document = AdfDocument.Parse("""
            {
              "version": 1,
              "type": "doc",
              "content": [
                {
                  "type": "paragraph",
                  "content": [
                    { "type": "text", "text": "See the " },
                    { "type": "text", "text": "design", "marks": [ { "type": "link", "attrs": { "href": "https://example.com/design" } } ] },
                    { "type": "text", "text": " and the " },
                    { "type": "text", "text": "plan", "marks": [ { "type": "strong" }, { "type": "link", "attrs": { "href": "https://example.com/plan" } } ] }
                  ]
                }
              ]
            }
            """);

        var links = document.Descendants()
            .OfType<AdfText>()
            .Select(text => text.GetMark<AdfLinkMark>()?.Href)
            .OfType<string>();

        Assert.Equal(["https://example.com/design", "https://example.com/plan"], links);
        #endregion
    }

    [Fact]
    public void Documentation_TryParse()
    {
        #region AdfDocument_TryParse
        // Not JSON
        Assert.False(AdfDocument.TryParse("Steps to reproduce", out _));

        // JSON, but the root is not a "doc" node
        Assert.False(AdfDocument.TryParse("""{ "type": "paragraph" }""", out _));

        // Parse throws an AdfException instead
        Assert.Throws<AdfException>(() => AdfDocument.Parse("""{ "type": "paragraph" }"""));
        #endregion
    }

    [Fact]
    public void Documentation_UnknownNodes()
    {
        #region AdfDocument_UnknownNodes
        var json = """{"version":1,"type":"doc","content":[{"type":"somethingNew","attrs":{"answer":42}}]}""";
        var document = AdfDocument.Parse(json);

        var unknown = Assert.IsType<AdfUnknownNode>(document.Content[0]);
        Assert.Equal("somethingNew", unknown.TypeName);
        Assert.Equal(42, unknown.RawJson.GetProperty("attrs").GetProperty("answer").GetInt32());

        // The node is written back unchanged
        Assert.Equal(json, document.ToJsonString());
        #endregion
    }

    [Fact]
    public void ParseReadsTheDocumentStructure()
    {
        var document = AdfDocument.Parse(SampleJson);

        Assert.Equal(1, document.Version);
        Assert.Equal(2, document.Content.Count);

        var heading = Assert.IsType<AdfHeading>(document.Content[0]);
        Assert.Equal(2, heading.Level);
        Assert.Equal("Title", Assert.IsType<AdfText>(heading.Content[0]).Text);

        var paragraph = Assert.IsType<AdfParagraph>(document.Content[1]);
        Assert.Equal(2, paragraph.Content.Count);

        var strong = Assert.IsType<AdfText>(paragraph.Content[1]);
        Assert.Equal("world", strong.Text);
        Assert.IsType<AdfStrongMark>(strong.Marks[0]);
    }

    [Fact]
    public void ParseFromJsonElement()
    {
        using var json = JsonDocument.Parse(SampleJson);
        var document = AdfDocument.Parse(json.RootElement);
        Assert.Equal(2, document.Content.Count);
    }

    [Fact]
    public void ParseFromJsonNode()
    {
        var node = JsonNode.Parse(SampleJson)!;
        var document = AdfDocument.Parse(node);
        Assert.Equal(2, document.Content.Count);
    }

    [Fact]
    public void ParseRejectsANonDocumentRoot()
    {
        Assert.Throws<AdfException>(() => AdfDocument.Parse("""{"type":"paragraph"}"""));
    }

    [Fact]
    public void ParseRejectsInvalidJson()
    {
        Assert.Throws<AdfException>(() => AdfDocument.Parse("not json"));
    }

    [Fact]
    public void ParseRejectsAStringWithAnUnpairedSurrogate()
    {
        var exception = Assert.Throws<AdfException>(() => AdfDocument.Parse("{\"type\":\"doc\",\"content\":[],\"version\":1,\"x\":\"\uDC8E\"}"));
        Assert.IsType<ArgumentException>(exception.InnerException);
        Assert.False(AdfDocument.TryParse("\uD800", out _));
    }

    [Fact]
    public void ParseRejectsAnEscapedUnpairedSurrogate()
    {
        var json = """{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"a\ud800"}]}]}""";
        var exception = Assert.Throws<AdfException>(() => AdfDocument.Parse(json));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
        using var document = JsonDocument.Parse(json);
        Assert.False(AdfDocument.TryParse(document.RootElement, out _));
    }

    [Theory]
    [InlineData("""{"type":"somethingNew","x\ud800":1}""")]
    [InlineData("""{"type":"paragraph","content":[{"type":"text","text":"a","marks":[{"type":"newMark","attrs":{"v":"\udc00"}}]}]}""")]
    [InlineData("""{"type":"paragraph","content":[{"type":"inlineCard","attrs":{"url":"https://example.com","data":{"name":"\ud800x"}}}]}""")]
    public void ParseRejectsAnEscapedUnpairedSurrogateInAValueItWritesBack(string node)
    {
        // The unknown nodes and marks and the JSON attributes are written back as they are read
        var json = $$"""{"type":"doc","version":1,"content":[{{node}}]}""";
        var exception = Assert.Throws<AdfException>(() => AdfDocument.Parse(json));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Fact]
    public void ParseIgnoresANumberAttributeOutOfTheRangeOfADouble()
    {
        // 1e400 reads as an infinity, which JSON cannot represent
        var document = AdfDocument.Parse("""{"type":"doc","version":1,"content":[{"type":"table","attrs":{"width":1e400},"content":[]}]}""");
        Assert.Null(Assert.IsType<AdfTable>(Assert.Single(document.Content)).Width);
        Assert.Equal("""{"version":1,"type":"doc","content":[{"type":"table"}]}""", document.ToJsonString());
    }

    [Fact]
    public void ParseKeepsTheEscapesOfAnUnknownNode()
    {
        var document = AdfDocument.Parse("""{"type":"doc","version":1,"content":[{"type":"somethingNew","x":"\u00E9\uD83D\uDE00\n"}]}""");
        Assert.Equal("""{"version":1,"type":"doc","content":[{"type":"somethingNew","x":"\u00E9\uD83D\uDE00\n"}]}""", document.ToJsonString());
    }

    [Fact]
    public void ParseJsonNodeRejectsAnEscapedUnpairedSurrogateInAnIgnoredProperty()
    {
        // The JsonNode overload writes the whole node, so it reads the strings the reader ignores
        var json = """{"type":"doc","version":1,"content":[],"extra":"a\ud800"}""";
        Assert.Empty(AdfDocument.Parse(json).Content);
        var exception = Assert.Throws<AdfException>(() => AdfDocument.Parse(JsonNode.Parse(json)!));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Fact]
    public void TryParseReturnsFalseForInvalidInput()
    {
        Assert.False(AdfDocument.TryParse("not json", out var document));
        Assert.Null(document);
    }

    [Fact]
    public void TryParseReturnsTrueForAValidDocument()
    {
        Assert.True(AdfDocument.TryParse(SampleJson, out var document));
        Assert.NotNull(document);
    }

    [Fact]
    public void GetMarkFindsAMarkByType()
    {
        var document = AdfDocument.Parse(SampleJson);
        var paragraph = document.Content[1];

        Assert.NotNull(paragraph.Content[1].GetMark<AdfStrongMark>());
        Assert.Null(paragraph.Content[0].GetMark<AdfStrongMark>());
    }

    [Fact]
    public void DescendantsEnumeratesEveryNode()
    {
        var document = AdfDocument.Parse(SampleJson);
        var kinds = document.Descendants().Select(n => n.Kind).ToList();

        Assert.Equal(
            [AdfNodeKind.Heading, AdfNodeKind.Text, AdfNodeKind.Paragraph, AdfNodeKind.Text, AdfNodeKind.Text],
            kinds);
    }

    [Fact]
    public void ToJsonStringRoundTrips()
    {
        var document = AdfDocument.Parse(SampleJson);
        var roundTripped = AdfDocument.Parse(document.ToJsonString());

        Assert.Equal(document.ToJsonString(), roundTripped.ToJsonString());
        Assert.Equal(document.ToMarkdown(), roundTripped.ToMarkdown());
    }

    [Fact]
    public void ToJsonStringWritesTheExpectedShape()
    {
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph
                {
                    Content = [new AdfText { Text = "Hello", Marks = [new AdfStrongMark()] }],
                },
            ],
        };

        Assert.Equal(
            """{"version":1,"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hello","marks":[{"type":"strong"}]}]}]}""",
            document.ToJsonString());
    }

    [Fact]
    public void NodesWithoutAttributesDoNotWriteAnEmptyAttrsObject()
    {
        var document = new AdfDocument { Content = [new AdfRule()] };
        Assert.Equal("""{"version":1,"type":"doc","content":[{"type":"rule"}]}""", document.ToJsonString());
    }

    [Fact]
    public void UnknownNodesArePreservedInsteadOfThrowing()
    {
        const string Json = """
            {"version":1,"type":"doc","content":[{"type":"unsupportedBlock","attrs":{"originalValue":{"type":"whatever"}}}]}
            """;

        var document = AdfDocument.Parse(Json);
        var unknown = Assert.IsType<AdfUnknownNode>(document.Content[0]);
        Assert.Equal("unsupportedBlock", unknown.TypeName);

        // The raw JSON is kept, so the node round-trips unchanged.
        Assert.Equal(Json.Trim(), document.ToJsonString());
    }

    [Fact]
    public void UnknownMarksArePreserved()
    {
        const string Json = """
            {"version":1,"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"a","marks":[{"type":"somethingNew","attrs":{"value":1}}]}]}]}
            """;

        var document = AdfDocument.Parse(Json);
        var text = (AdfText)document.Content[0].Content[0];
        var mark = Assert.IsType<AdfUnknownMark>(text.Marks[0]);
        Assert.Equal("somethingNew", mark.TypeName);
        Assert.Equal(Json.Trim(), document.ToJsonString());
    }

    [Fact]
    public void ExtensionParametersArePreserved()
    {
        const string Json = """
            {"version":1,"type":"doc","content":[{"type":"extension","attrs":{"extensionKey":"k","extensionType":"t","parameters":{"a":[1,2]}}}]}
            """;

        var document = AdfDocument.Parse(Json);
        var extension = Assert.IsType<AdfExtension>(document.Content[0]);
        Assert.Equal("k", extension.ExtensionKey);
        Assert.Equal(Json.Trim(), document.ToJsonString());
    }

    [Fact]
    public void MissingVersionDefaultsToOne()
    {
        var document = AdfDocument.Parse("""{"type":"doc","content":[]}""");
        Assert.Equal(1, document.Version);
    }

    [Theory]
    [InlineData("1704067200000", "2024-01-01T00:00:00+00:00")]
    [InlineData("1704067200", "2024-01-01T00:00:00+00:00")]
    [InlineData("45792000000", "1971-06-15T00:00:00+00:00")]
    public void DateTimestampsAreReadAsMillisecondsWithASecondsFallback(string timestamp, string expected)
    {
        var date = new AdfDate { Timestamp = timestamp };
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), date.GetDateTimeOffset());
    }

    [Fact]
    public void ANonNumericDateTimestampHasNoValue()
    {
        Assert.Null(new AdfDate { Timestamp = "not a date" }.GetDateTimeOffset());
    }

    [Theory]
    [InlineData("1767225667225600000")]
    [InlineData("-1767225667225600000")]
    [InlineData("253402300800000")]
    [InlineData("-62135596800001")]
    [InlineData("9223372036854775807")]
    [InlineData("-9223372036854775808")]
    public void AnOutOfRangeDateTimestampHasNoValue(string timestamp)
    {
        Assert.Null(new AdfDate { Timestamp = timestamp }.GetDateTimeOffset());
    }

    [Theory]
    [InlineData("253402300799999", "9999-12-31T23:59:59.999+00:00")]
    [InlineData("-62135596800000", "0001-01-01T00:00:00+00:00")]
    [InlineData("9999999999", "2286-11-20T17:46:39+00:00")]
    [InlineData("10000000000", "1970-04-26T17:46:40+00:00")]
    [InlineData("-9999999999", "1653-02-10T06:13:21+00:00")]
    [InlineData("-10000000000", "1969-09-07T06:13:20+00:00")]
    public void DateTimestampsAtTheEdgesOfTheRangeAreRead(string timestamp, string expected)
    {
        var date = new AdfDate { Timestamp = timestamp };
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), date.GetDateTimeOffset());
    }

    [Fact]
    public void DocumentsCanBeBuiltAndConvertedWithoutParsing()
    {
        var document = new AdfDocument
        {
            Content =
            [
                new AdfHeading { Level = 1, Content = [new AdfText { Text = "Title" }] },
                new AdfBulletList
                {
                    Content =
                    [
                        new AdfListItem { Content = [new AdfParagraph { Content = [new AdfText { Text = "one" }] }] },
                        new AdfListItem { Content = [new AdfParagraph { Content = [new AdfText { Text = "two" }] }] },
                    ],
                },
            ],
        };

        Assert.Equal("# Title\n\n- one\n- two", document.ToMarkdown());
    }

    [Fact]
    public void AnEmptyDocumentIsWrittenWithItsContent()
    {
        const string Json = """{"version":1,"type":"doc","content":[]}""";
        Assert.Equal(Json, new AdfDocument().ToJsonString());
        Assert.Equal(Json, AdfDocument.Parse(Json).ToJsonString());
        Assert.Equal(Json, AdfDocument.Parse("""{"version":1,"type":"doc"}""").ToJsonString());
    }

    [Fact]
    public void ParseJsonNodeRejectsANodeWithTooManyLevels()
    {
        var node = new JsonObject { ["type"] = "paragraph" };
        for (var i = 0; i < 100; i++)
        {
            node = new JsonObject { ["type"] = "blockquote", ["content"] = new JsonArray(node) };
        }

        var document = new JsonObject { ["type"] = "doc", ["version"] = 1, ["content"] = new JsonArray(node) };
        var exception = Assert.Throws<AdfException>(() => AdfDocument.Parse(document));
        Assert.IsAssignableTo<JsonException>(exception.InnerException);
    }

    // The types of the nodes and of the marks of the full schema of ADF (@atlaskit/adf-schema 57.9.1)
    [Theory]
    [InlineData("blockCard")]
    [InlineData("blockquote")]
    [InlineData("blockTaskItem")]
    [InlineData("bodiedExtension")]
    [InlineData("bodiedSyncBlock")]
    [InlineData("bulletList")]
    [InlineData("caption")]
    [InlineData("codeBlock")]
    [InlineData("date")]
    [InlineData("decisionItem")]
    [InlineData("decisionList")]
    [InlineData("embedCard")]
    [InlineData("emoji")]
    [InlineData("expand")]
    [InlineData("extension")]
    [InlineData("hardBreak")]
    [InlineData("heading")]
    [InlineData("inlineCard")]
    [InlineData("inlineExtension")]
    [InlineData("layoutColumn")]
    [InlineData("layoutSection")]
    [InlineData("listItem")]
    [InlineData("media")]
    [InlineData("mediaGroup")]
    [InlineData("mediaInline")]
    [InlineData("mediaSingle")]
    [InlineData("mention")]
    [InlineData("nestedExpand")]
    [InlineData("orderedList")]
    [InlineData("panel")]
    [InlineData("paragraph")]
    [InlineData("placeholder")]
    [InlineData("rule")]
    [InlineData("status")]
    [InlineData("syncBlock")]
    [InlineData("table")]
    [InlineData("tableCell")]
    [InlineData("tableHeader")]
    [InlineData("tableRow")]
    [InlineData("taskItem")]
    [InlineData("taskList")]
    [InlineData("text")]
    public void EveryNodeTypeOfTheSchemaIsKnown(string type)
    {
        var document = AdfDocument.Parse($$"""{"version":1,"type":"doc","content":[{"type":"{{type}}"}]}""");
        var node = Assert.Single(document.Content);
        Assert.NotEqual(AdfNodeKind.Unknown, node.Kind);

        using var json = JsonDocument.Parse(document.ToJsonString());
        Assert.Equal(type, json.RootElement.GetProperty("content")[0].GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("alignment")]
    [InlineData("annotation")]
    [InlineData("backgroundColor")]
    [InlineData("border")]
    [InlineData("breakout")]
    [InlineData("code")]
    [InlineData("dataConsumer")]
    [InlineData("em")]
    [InlineData("fontSize")]
    [InlineData("fragment")]
    [InlineData("indentation")]
    [InlineData("link")]
    [InlineData("strike")]
    [InlineData("strong")]
    [InlineData("subsup")]
    [InlineData("textColor")]
    [InlineData("underline")]
    public void EveryMarkTypeOfTheSchemaIsKnown(string type)
    {
        var document = AdfDocument.Parse($$"""{"version":1,"type":"doc","content":[{"type":"paragraph","marks":[{"type":"{{type}}"}]}]}""");
        var mark = Assert.Single(Assert.Single(document.Content).Marks);
        Assert.NotEqual(AdfMarkKind.Unknown, mark.Kind);

        using var json = JsonDocument.Parse(document.ToJsonString());
        Assert.Equal(type, json.RootElement.GetProperty("content")[0].GetProperty("marks")[0].GetProperty("type").GetString());
    }

    [Fact]
    public void EveryKindIsATypeOfTheSchema()
    {
        // The two lists above cover every kind: a kind that is added must be added to them
        var nodeTypes = GetInlineData(nameof(EveryNodeTypeOfTheSchemaIsKnown)).Select(type => AdfDocument.Parse($$"""{"type":"doc","content":[{"type":"{{type}}"}]}""").Content[0].Kind);
        Assert.Equal(Enum.GetValues<AdfNodeKind>().Where(kind => kind is not AdfNodeKind.Unknown).Order(), nodeTypes.Order());

        var markTypes = GetInlineData(nameof(EveryMarkTypeOfTheSchemaIsKnown)).Select(type => AdfDocument.Parse($$"""{"type":"doc","content":[{"type":"text","marks":[{"type":"{{type}}"}]}]}""").Content[0].Marks[0].Kind);
        Assert.Equal(Enum.GetValues<AdfMarkKind>().Where(kind => kind is not AdfMarkKind.Unknown).Order(), markTypes.Order());

        static IEnumerable<string> GetInlineData(string methodName) => typeof(AdfDocumentTests).GetMethod(methodName)!
            .GetCustomAttributes(typeof(InlineDataAttribute), inherit: false)
            .Cast<InlineDataAttribute>()
            .Select(attribute => (string)attribute.Data[0]!);
    }

    [Theory]
    [InlineData("""{"type":"taskList","attrs":{"localId":"1"},"content":[{"type":"blockTaskItem","attrs":{"state":"DONE","localId":"2"},"content":[{"type":"paragraph"}]}]}""")]
    [InlineData("""{"type":"syncBlock","attrs":{"resourceId":"r","localId":"1"}}""")]
    [InlineData("""{"type":"bodiedSyncBlock","attrs":{"resourceId":"r","localId":"1"},"content":[{"type":"paragraph"}]}""")]
    [InlineData("""{"type":"panel","attrs":{"panelType":"custom","panelIcon":":a:","panelIconId":"id","panelIconText":"A","panelColor":"#fff"},"content":[{"type":"paragraph"}]}""")]
    [InlineData("""{"type":"paragraph","content":[{"type":"text","text":"a"}],"marks":[{"type":"fontSize","attrs":{"fontSize":"small"}}]}""")]
    [InlineData("""{"type":"table","marks":[{"type":"dataConsumer","attrs":{"sources":["a","b"]}},{"type":"fragment","attrs":{"localId":"1","name":"n"}}]}""")]
    public void TheAttributesOfTheSchemaAreWrittenBack(string node)
    {
        var json = $$"""{"version":1,"type":"doc","content":[{{node}}]}""";
        var expected = JsonNode.Parse(json);
        var actual = JsonNode.Parse(AdfDocument.Parse(json).ToJsonString());
        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected: {expected}\nActual: {actual}");
    }
}
