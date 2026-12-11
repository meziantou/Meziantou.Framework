using Meziantou.Framework.Toml.Serialization;
using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Tests;

public class NewApiMetadataStoreRoundtripTests
{
    private sealed class Sample
    {
        public int Value { get; set; }
    }

    private sealed class Config
    {
        public string? Name { get; set; }

        public Server? Server { get; set; }

        public List<Product>? Products { get; set; }
    }

    private sealed class Server
    {
        public string? Host { get; set; }

        public int Port { get; set; }
    }

    private sealed class Product
    {
        public string? Name { get; set; }

        public int Sku { get; set; }
    }

    private const string DocumentWithBlankLines =
        "\n" +
        "# Top comment\n" +
        "\n" +
        "Name = \"app\"\n" +
        "\n" +
        "\n" +
        "# Server comment\n" +
        "\n" +
        "# Server header comment\n" +
        "[Server]\n" +
        "Host = \"localhost\"\n" +
        "\n" +
        "Port = 8080\n" +
        "\n" +
        "[[Products]]\n" +
        "Name = \"Hammer\"\n" +
        "Sku = 1\n";

    [Fact]
    public void MetadataStore_DeserializeThenSerialize_PreservesTriviaAndHexIntegers()
    {
        var store = new TomlMetadataStore();
        var options = new TomlSerializerOptions
        {
            MetadataStore = store,
        };

        var sample = TomlSerializer.Deserialize<Sample>(
            """
            # Leading comment
            Value = 0x2A # Trailing comment
            """,
            options);

        var toml = TomlSerializer.Serialize(sample, options);

        Assert.Contains("# Leading comment", toml);
        Assert.Contains("# Trailing comment", toml);
        Assert.Contains("Value = 0x", toml);
    }

    [Theory]
    [InlineData("# header comment\n[server]  # trailing header\n# before key\nport = 80 # trailing kv\n# before second\nhost = 'x'\n")]
    [InlineData("[tool]\nk = 1\n[tool.tool]\n# c\nx = 1\n")]
    [InlineData("[a]\n# about a.a\na = 1 # trailing\n")]
    [InlineData("# first\n[[items]] # one\nname = 'a'\n")]
    [InlineData("[server]\nport = 1\n# inner\n[server.server]\nport = 2\n")]
    [InlineData("a = 1\n\n[t]\nb = 2\n\n\n# c\n[[u]]\nc = 3\n")]
    [InlineData("\n[t]\nb = 2\n")]
    [InlineData("[[x]]\n\n[x.y]\nz = 1\n")]
    [InlineData("a = 1\n\n  [t]\n  b = 2\n")]
    [InlineData("title = \"app\"\n\n# Leaf comment\n[a.b.c] # Trailing comment\nx = 1\n")]
    [InlineData("# Super-table comment\n[a]\n[a.b]\nx = 1\n")]
    [InlineData("[a] # Super-table trailing\n[a.b]\nx = 1\n")]
    [InlineData("# Middle comment\n[a.b]\n[a.b.c]\nx = 1\n")]
    public void MetadataStore_CommentsAroundHeaders_RoundTrip(string toml)
    {
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };

        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(toml, options), options);

        Assert.Equal(toml, output);
    }

    [Fact]
    public void MetadataStore_CommentsAroundArrayOfTablesHeaders_AreKept()
    {
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };
        var toml = "# first\n[[items]]\nname = 'a'\n\n# second\n[[items]] # two\nname = 'b'\n";

        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(toml, options), options);

        // The second header has no key of its own to hold its comments, so they move to its first key
        Assert.Equal("# first\n[[items]]\nname = 'a'\n\n[[items]]\n# second\n# two\nname = 'b'\n", output);
    }

    // The header of a table without key/values and comments is not written, but the blank lines before it are
    [Theory]
    [InlineData("title = \"app\"\n\n\n[a]\n[a.b]\nx = 1\n", "title = \"app\"\n\n\n[a.b]\nx = 1\n")]
    [InlineData("title = \"app\"\n\n\n[a]\n[a.b]\n[a.b.c]\nx = 1\n[a.b.d]\ny = 2\n", "title = \"app\"\n\n\n[a.b.c]\nx = 1\n[a.b.d]\ny = 2\n")]
    [InlineData("\n\n[a]\n[a.b]\nx = 1\n", "\n\n[a.b]\nx = 1\n")]
    public void MetadataStore_HeaderOfATableWithoutKeyValues_KeepsItsBlankLines(string toml, string expected)
    {
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };

        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(toml, options), options);

        Assert.Equal(expected, output);
    }

    [Fact]
    public void MetadataStore_HeaderWithACommentAfterItsLine_IsWritten()
    {
        var store = new TomlMetadataStore();
        var table = new TomlTable { ["a"] = new TomlTable { ["b"] = new TomlTable { ["x"] = 1L } } };
        var metadata = new TomlPropertiesMetadata();
        metadata.SetProperty("a", new TomlPropertyMetadata
        {
            TrailingTriviaAfterEndOfLine = [new TomlTriviaMetadata(TomlTriviaKind.Comment, "# After header"), new TomlTriviaMetadata(TomlTriviaKind.NewLine, "\n")],
        });
        store.SetProperties(table, metadata);

        var toml = TomlSerializer.Serialize(table, new TomlSerializerOptions { MetadataStore = store });

        Assert.Equal("[a]\n# After header\n[a.b]\nx = 1\n", toml);
    }

    [Fact]
    public void MetadataStore_TomlTable_KeepsBlankLines()
    {
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };

        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(DocumentWithBlankLines, options), options);

        Assert.Equal(DocumentWithBlankLines, output);
    }

    [Fact]
    public void MetadataStore_Poco_KeepsBlankLines()
    {
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };

        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<Config>(DocumentWithBlankLines, options), options);

        Assert.Equal(DocumentWithBlankLines, output);
    }

    [Fact]
    public void WithoutMetadataStore_BlankLinesAreNotWritten()
    {
        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(DocumentWithBlankLines));

        Assert.Equal("Name = \"app\"\n[Server]\nHost = \"localhost\"\nPort = 8080\n[[Products]]\nName = \"Hammer\"\nSku = 1\n", output);
    }

    // The comments of a later element go after its header, without the blank lines before it: the writer separates the elements
    [Fact]
    public void MetadataStore_ArrayOfTablesElements_DoNotDoubleBlankLines()
    {
        const string Toml = "[[Products]]\nName = \"Hammer\"\n\n\n# Second product comment\n[[Products]]\nName = \"Nail\"\n\n[[Products]]\nName = \"Screw\"\n";
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };

        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(Toml, options), options);

        Assert.Equal("[[Products]]\nName = \"Hammer\"\n\n[[Products]]\n# Second product comment\nName = \"Nail\"\n\n[[Products]]\nName = \"Screw\"\n", output);
    }

    [Fact]
    public void MetadataStore_BlankLinesInAMultilineArray_AreNotKept()
    {
        const string Toml = "Values = [\n  1,\n\n  2,\n]\n\nName = \"app\"\n";
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };

        var output = TomlSerializer.Serialize(TomlSerializer.Deserialize<TomlTable>(Toml, options), options);

        Assert.Equal("Values = [1, 2]\n\nName = \"app\"\n", output);
    }

    public static TheoryData<string, TomlInlineTablePolicy, TomlTableArrayStyle> CorpusWithLayouts()
    {
        var data = new TheoryData<string, TomlInlineTablePolicy, TomlTableArrayStyle>();
        foreach (var name in StandardTests.ListToml11CaseNames("valid"))
        {
            if (StandardTests.GetCase(name).Toml is { } toml && toml.Contains('#', StringComparison.Ordinal))
            {
                foreach (var policy in Enum.GetValues<TomlInlineTablePolicy>())
                {
                    foreach (var style in Enum.GetValues<TomlTableArrayStyle>())
                    {
                        data.Add(name, policy, style);
                    }
                }
            }
        }

        return data;
    }

    /// <summary>Comments are written on their own lines, so they never hide a key, a header or a value.</summary>
    [Theory]
    [MemberData(nameof(CorpusWithLayouts))]
    public void MetadataStore_CorpusWithComments_KeepsTheData(string name, TomlInlineTablePolicy policy, TomlTableArrayStyle style)
    {
        var toml = StandardTests.GetCase(name).Toml!;
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore(), InlineTablePolicy = policy, TableArrayStyle = style };
        var model = TomlSerializer.Deserialize<TomlTable>(toml, options)!;

        var output = TomlSerializer.Serialize(model, options);

        TomlDocument.Parse(output).Dispose();
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(ModelHelper.ToJson(model), ModelHelper.ToJson(TomlSerializer.Deserialize<TomlTable>(output))), output);
    }
}
