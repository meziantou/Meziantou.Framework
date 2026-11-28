using System;
using System.Collections.Generic;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

#pragma warning disable CA1002 // The readme models use List<T> on purpose
#pragma warning disable CA1819 // The readme models use arrays on purpose
#pragma warning disable MA0048 // File name must match type name

public class BasicTests
{
    [Fact]
    public void TestTableArraysContainingPrimitiveArraysSerialize()
    {
        var test = @"[[table_array]]
primitive_list = [4, 5, 6]
";

        var model = TomlSerializer.Deserialize<TomlTable>(test);
        Assert.NotNull(model);
        var tomlOut = TomlSerializer.Serialize(model!);

        Assert.Equal(test.ReplaceLineEndings("\n"), tomlOut.ReplaceLineEndings("\n"));
    }

    // The model is built from the parsed document, or token by token when the metadata store records the comments: both
    // give the same nodes
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TestModelMembersReadArraysOfTablesAndInlineTables(bool useMetadataStore)
    {
        var options = new TomlSerializerOptions { MetadataStore = useMetadataStore ? new TomlMetadataStore() : null };
        var model = TomlSerializer.Deserialize<Dictionary<string, TomlNode>>("""
            inline = { a = 1, b.c = [1, { d = 2 }] }

            [[tables]]
            name = "x"

            [[tables]]
            name = "y"
            [tables.sub]
            e = 3
            """, options)!;

        var inline = Assert.IsType<TomlTable>(model["inline"]);
        Assert.True(inline.IsInline);
        Assert.Equal(1L, (long)inline["a"]!);
        var values = Assert.IsType<TomlArray>(inline["b"]!["c"]);
        Assert.True(Assert.IsType<TomlTable>(values[1]).IsInline);

        var tables = Assert.IsType<TomlTableArray>(model["tables"]);
        Assert.HasCount(2, tables);
        Assert.Same(tables, tables[1].Parent);
        Assert.False(tables[1].IsInline);
        Assert.Equal(3L, (long)tables[1]["sub"]!["e"]!);

        var array = TomlSerializer.Deserialize<Dictionary<string, TomlArray>>("[[tables]]\nname = \"x\"\n[[tables]]\nname = \"y\"", options)!["tables"];
        Assert.HasCount(2, array);
        Assert.Same(array, array[1].Parent);
        Assert.Equal("y", (string?)array[1]["name"]);
    }

    [Fact]
    public void TestHelloWorld()
    {
        var toml = @"global = ""this is a string""
# This is a comment of a table
[my_table]
key = 1 # Comment a key
value = true
 list = [4, 5, 6]
";

        var model = TomlSerializer.Deserialize<TomlTable>(toml);
        Assert.NotNull(model);
        var nonNullModel = model!;
        // Prints "this is a string"
        var global = nonNullModel["global"];
        TestContext.Current.TestOutputHelper?.WriteLine($"found global = \"{global}\"");
        Assert.Equal("this is a string", global);
        // Prints 1
        var key = ((TomlTable)nonNullModel["my_table"]!)["key"];
        TestContext.Current.TestOutputHelper?.WriteLine($"found key = {key}");
        Assert.Equal(1L, key);
        // Check list
        var list = (TomlArray)((TomlTable)nonNullModel["my_table"]!)["list"]!;
        TestContext.Current.TestOutputHelper?.WriteLine($"found list = {string.Join(", ", list)}");
        Assert.Equal(new TomlArray() { 4, 5, 6 }, list);
    }

    [Theory]
    [InlineData(7, 32, 0, 0)]
    [InlineData(7, 32, 0, 999)]
    [InlineData(0, 32, 0, 0)]
    public void TestLocalTime(int hour, int minute, int second, int millisecond)
    {
        var toml = $@"time = {hour:D2}:{minute:D2}:{second:D2}.{millisecond:D3}";
        var model = TomlSerializer.Deserialize<TomlTable>(toml);
        Assert.NotNull(model);
        var localTime = (TomlDateTime)model!["time"]!;

        Assert.Equal(hour, localTime.DateTime.Hour);
        Assert.Equal(minute, localTime.DateTime.Minute);
        Assert.Equal(second, localTime.DateTime.Second);
        Assert.Equal(millisecond, localTime.DateTime.Millisecond);
    }

    [Fact]
    public void TestEmptyComment()
    {
        var input = "#\n"u8;

        using var document = TomlDocument.Parse(input.ToArray());
        Assert.Equal(0, document.RootElement.GetPropertyCount());

        var reader = new Utf8TomlReader(input, new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Allow });
        Assert.True(reader.Read());
        Assert.Equal(Utf8TomlTokenType.Comment, reader.TokenType);
        Assert.Equal("#", System.Text.Encoding.UTF8.GetString(reader.TokenSpan));
        Assert.False(reader.Read());
    }

    [Fact]
    public void TestIntegerOverflowIsRejected()
    {
        // TOML requires an error when an integer cannot be represented as a
        // signed 64-bit value; a positive literal in [2^63, 2^64-1] must not
        // silently wrap to a negative long.
        using (var document = TomlDocument.Parse("a = 9223372036854775807")) // long.MaxValue
        {
            Assert.Equal(long.MaxValue, document.RootElement.GetProperty("a").GetInt64());
        }

        using (var document = TomlDocument.Parse("a = -9223372036854775808")) // long.MinValue
        {
            Assert.Equal(long.MinValue, document.RootElement.GetProperty("a").GetInt64());
        }

        Assert.Throws<TomlException>(() => TomlDocument.Parse("a = 9223372036854775808").Dispose());   // 2^63
        Assert.Throws<TomlException>(() => TomlDocument.Parse("a = 18446744073709551615").Dispose());  // 2^64-1
    }

    [Fact]
    public void SimpleTest()
    {
        var test = @"[table-1]
key1 = ""some string""    # This is a comment
key2 = 123
Key3 = true
Key4 = false
Key5 = +inf

[table-2]
key1 = ""another string""
key2 = 456
";
        using var document = TomlDocument.Parse(test);
        var table1 = document.RootElement.GetProperty("table-1");
        Assert.Equal("some string", table1.GetProperty("key1").GetString());
        Assert.Equal(123, table1.GetProperty("key2").GetInt64());
        Assert.True(table1.GetProperty("Key3").GetBoolean());
        Assert.False(table1.GetProperty("Key4").GetBoolean());
        Assert.Equal(double.PositiveInfinity, table1.GetProperty("Key5").GetDouble());
        Assert.Equal(["key1", "key2", "Key3", "Key4", "Key5"], table1.EnumerateTable().Select(property => property.Name));

        var table2 = document.RootElement.GetProperty("table-2");
        Assert.Equal("another string", table2.GetProperty("key1").GetString());
        Assert.Equal(456, table2.GetProperty("key2").GetInt64());
    }

    [Fact]
    public void TestInlineArray()
    {
        var input = @"x = [1,
2,
3
]
";
        var model = TomlSerializer.Deserialize<TomlTable>(input);
        Assert.NotNull(model);
        var array = model!["x"] as TomlArray;
        Assert.NotNull(array);
        var nonNullArray = array!;
        Assert.HasCount(3, nonNullArray);
        Assert.Equal(1L, nonNullArray[0]);
        Assert.Equal(2L, nonNullArray[1]);
        Assert.Equal(3L, nonNullArray[2]);
    }

    [Fact]
    public void ReadmeExample_SerializeAndDeserialize()
    {
        #region TomlSerializer_SerializeAndDeserialize
        var toml = TomlSerializer.Serialize(new Person("Ada", 37));
        Assert.Equal("""
            Name = "Ada"
            Age = 37

            """, toml);

        var person = TomlSerializer.Deserialize<Person>(toml);
        Assert.Equal(new Person("Ada", 37), person);
        #endregion
    }

    [Fact]
    public void ReadmeExample_TryDeserialize()
    {
        #region TomlSerializer_TryDeserialize
        var toml = "Port = \"not a number\"";

        var success = TomlSerializer.TryDeserialize<ServerConfig>(toml, out var config);
        Assert.False(success); // Invalid input
        Assert.Null(config);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ArrayOfTables()
    {
        #region TomlSerializer_WriteArrayOfTables
        var toml = TomlSerializer.Serialize(new Config { Package = [new Package { Name = "core" }, new Package { Name = "tools" }] });

        Assert.Equal("""
            [[Package]]
            Name = "core"

            [[Package]]
            Name = "tools"

            """, toml);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Options()
    {
        #region TomlSerializerOptions_Create
        var options = new TomlSerializerOptions
        {
            PropertyNamingPolicy = TomlNamingPolicy.SnakeCaseLower,
            PreferredObjectCreationHandling = TomlObjectCreationHandling.Replace,
            WriteIndented = true,
            IndentSize = 4,
            MaxDepth = 64,
            DefaultIgnoreCondition = TomlIgnoreCondition.WhenWritingNull,
        };

        var config = new ServerConfig { Host = "example.com" };
        var toml = TomlSerializer.Serialize(config, options);
        Assert.Equal("""
            host = "example.com"
            port = 8080

            """, toml);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Populate()
    {
        #region TomlObjectCreationHandling_PopulateRead
        var configuration = TomlSerializer.Deserialize<ReleaserConfiguration>("Channels = [\"beta\"]");

        Assert.Equal(["stable", "beta"], configuration!.Channels);
        #endregion
    }

    [Fact]
    public void ReadmeExample_SingleOrArray()
    {
        #region TomlSingleOrArray_Read
        var single = TomlSerializer.Deserialize<PackagingConfiguration>("rid = \"win-x64\"");
        var array = TomlSerializer.Deserialize<PackagingConfiguration>("rid = [\"win-x64\", \"linux-x64\"]");

        Assert.Equal(["win-x64"], single!.RuntimeIdentifiers);
        Assert.Equal(["win-x64", "linux-x64"], array!.RuntimeIdentifiers);
        #endregion
    }

    [Fact]
    public void ReadmeExample_FormattingAttributes()
    {
        #region TomlFormattingAttributes_Write
        var toml = TomlSerializer.Serialize(new FormattedConfig
        {
            Package = [new Package { Name = "core" }],
            Owner = new Owner { Name = "Ada" },
        });

        Assert.Equal("""
            Description = 'plain text'
            Owner = {Name = "Ada"}
            [[Package]]
            Name = "core"

            """, toml);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Attributes()
    {
        #region TomlAttributes_Read
        var database = TomlSerializer.Deserialize<DatabaseConfig>("Host = \"localhost\"\nport_number = 5432");
        var endpoint = TomlSerializer.Deserialize<Endpoint>("Host = \"localhost\"\nPort = 80");

        Assert.Equal("localhost:5432", database!.ConnectionString);
        Assert.Equal("Host = \"localhost\"\nport_number = 5432\n", TomlSerializer.Serialize(database));
        Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<DatabaseConfig>("port_number = 5432"));
        Assert.Equal(80, endpoint!.Port);
        #endregion
    }

    [Fact]
    public void ReadmeExample_LifecycleCallbacks()
    {
        #region TomlLifecycleCallbacks_Read
        Assert.Equal(8080, TomlSerializer.Deserialize<ValidatedConfig>("")!.Port);
        Assert.Throws<InvalidOperationException>(() => TomlSerializer.Deserialize<ValidatedConfig>("Port = 0"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_CustomConverter()
    {
        #region TomlConverter_Register
        var options = new TomlSerializerOptions { Converters = [new UpperCaseStringConverter()] };

        var toml = TomlSerializer.Serialize(new ServerConfig(), options);
        Assert.Equal("Host = \"LOCALHOST\"\nPort = 8080\n", toml);
        #endregion

        var generated = TomlSerializer.Serialize(new ServerConfig(), ConverterContext.Default.ServerConfig);
        Assert.Equal("Host = \"LOCALHOST\"\nPort = 8080\n", generated);
        Assert.Equal("HOST", TomlSerializer.Deserialize<ServerConfig>("Host = \"host\"", options)!.Host);
    }

    [Fact]
    public void ReadmeExample_StringEnumConverter()
    {
        #region TomlStringEnumConverter_Options
        var options = new TomlSerializerOptions { Converters = [new TomlStringEnumConverter()] };
        #endregion

        Assert.Equal("Level = \"warn\"\n", TomlSerializer.Serialize(new Dictionary<string, LogLevel> { ["Level"] = LogLevel.Warning }));
        Assert.Equal("Level = \"warn\"\n", TomlSerializer.Serialize(new Dictionary<string, LogLevel> { ["Level"] = LogLevel.Warning }, options));
        Assert.Equal(LogLevel.Warning, TomlSerializer.Deserialize<Dictionary<string, LogLevel>>("Level = \"Warning\"")!["Level"]);
        Assert.Equal(LogLevel.Information, TomlSerializer.Deserialize<Dictionary<string, LogLevel>>("Level = \"information\"")!["Level"]);
    }

    [Fact]
    public void ReadmeExample_ExtensionData()
    {
        #region TomlExtensionData_Read
        var config = TomlSerializer.Deserialize<ExtensibleConfig>("Name = \"app\"\nversion = 2");

        Assert.Equal("app", config!.Name);
        Assert.Equal(2L, config.Extra!["version"]);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Polymorphism()
    {
        #region TomlPolymorphism_Read
        var shelter = TomlSerializer.Deserialize<Dictionary<string, List<Animal>>>("""
            [[animals]]
            kind = "cat"
            Name = "Whiskers"
            Indoor = true

            [[animals]]
            kind = "dog"
            Name = "Rex"
            Breed = "Labrador"
            """)!;

        var animals = shelter["animals"];
        Assert.True(Assert.IsType<Cat>(animals[0]).Indoor);
        Assert.Equal("Labrador", Assert.IsType<Dog>(animals[1]).Breed);
        Assert.Equal("Rex", animals[1].Name);
        #endregion
    }

    [Fact]
    public void ReadmeExample_SourceGeneration()
    {
        #region TomlSerializerContext_Use
        var config = new ServerConfig { Port = 443 };
        var toml = TomlSerializer.Serialize(config, ServerContext.Default.ServerConfig);
        Assert.Equal("host = \"localhost\"\nport = 443\n", toml);

        var roundTrip = TomlSerializer.Deserialize(toml, ServerContext.Default.ServerConfig);
        Assert.Equal(443, roundTrip!.Port);

        // APIs taking a Type accept a context
        var value = TomlSerializer.Deserialize(toml, typeof(ServerConfig), ServerContext.Default);
        Assert.IsType<ServerConfig>(value);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ReadDocumentObjectModel()
    {
        #region TomlTable_Read
        var table = TomlSerializer.Deserialize<TomlTable>("""
            title = "My App"

            [database]
            host = "localhost"
            ports = [8000, 8001]
            """)!;

        var title = (string?)table["title"];
        var database = (TomlTable)table["database"]!;
        var firstPort = (long)((TomlArray)database["ports"]!)[0];

        Assert.Equal("My App", title);
        Assert.Equal(8000L, firstPort);
        #endregion
    }

    [Fact]
    public void ReadmeExample_BuildDocumentObjectModel()
    {
        #region TomlTable_Build
        var document = new TomlTable
        {
            ["title"] = "My App",
            ["owner"] = new TomlTable(inline: true) { ["name"] = "Ada" },
            ["database"] = new TomlTable
            {
                ["ports"] = new TomlArray { 8000L, 8001L },
            },
            ["servers"] = new TomlTableArray
            {
                new TomlTable { ["name"] = "alpha" },
                new TomlTable { ["name"] = "beta" },
            },
        };

        var toml = TomlSerializer.Serialize(document);
        Assert.Equal("""
            title = "My App"
            owner = {name = "Ada"}
            [database]
            ports = [8000, 8001]
            [[servers]]
            name = "alpha"

            [[servers]]
            name = "beta"

            """, toml);
        #endregion
    }

    [Fact]
    public void ReadmeExample_MetadataStore()
    {
        #region TomlMetadataStore_Read
        var toml = """
            # The name of the application
            title = 'My App' # shown in the title bar
            """;

        var store = new TomlMetadataStore();
        var options = new TomlSerializerOptions { MetadataStore = store };
        var model = TomlSerializer.Deserialize<TomlTable>(toml, options)!;

        Assert.True(store.TryGetProperties(model, out var metadata));
        Assert.True(metadata.TryGetProperty("title", out var property));
        Assert.Equal("# The name of the application", property.LeadingTrivia![0].Text);
        Assert.Equal("# shown in the title bar", property.TrailingTrivia![1].Text);
        Assert.Equal(TomlPropertyDisplayKind.StringLiteral, property.DisplayKind);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Utf8TomlReader()
    {
        #region Utf8TomlReader_Read
        var reader = new Utf8TomlReader("""
            # config
            [server]
            host = "localhost"
            ports = [8080, 8081]
            """u8, new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Allow });

        var tokens = new List<string>();
        while (reader.Read())
        {
            var text = reader.TokenType switch
            {
                Utf8TomlTokenType.PropertyName or Utf8TomlTokenType.String or Utf8TomlTokenType.Comment => reader.GetString(),
                Utf8TomlTokenType.Integer => reader.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };

            tokens.Add(text is null ? reader.TokenType.ToString() : $"{reader.TokenType} {text}");
        }

        Assert.Equal(
        [
            "Comment  config",
            "TableHeader",
            "PropertyName server",
            "PropertyName host",
            "String localhost",
            "PropertyName ports",
            "StartArray",
            "Integer 8080",
            "Integer 8081",
            "EndArray",
        ], tokens);
        #endregion
    }

    [Fact]
    public void ReadmeExample_TomlDocument()
    {
        #region TomlDocument_Parse
        using var document = TomlDocument.Parse("""
            title = "My App"

            [server]
            host = "localhost"
            port = 8080

            [[products]]
            name = "Hammer"

            [[products]]
            name = "Nail"
            """);

        var root = document.RootElement;
        Assert.True(root.TryGetProperty("server", out var server));
        Assert.Equal("localhost", server.GetProperty("host").GetString());
        Assert.Equal(8080, server.GetProperty("port").GetInt64());
        Assert.False(server.TryGetProperty("timeout", out _));

        var keys = new List<string>();
        foreach (var property in root.EnumerateTable())
        {
            keys.Add($"{property.Name}: {property.Value.ValueKind}");
        }

        Assert.Equal(["title: String", "server: Table", "products: Array"], keys);

        var products = root.GetProperty("products");
        Assert.True(products.IsArrayOfTables);
        var names = new List<string>();
        foreach (var product in products.EnumerateArray())
        {
            names.Add(product.GetProperty("name").GetString());
        }

        Assert.Equal(["Hammer", "Nail"], names);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Utf8TomlWriter()
    {
        #region Utf8TomlWriter_Write
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer))
        {
            writer.WritePropertyName("title");
            writer.WriteStringValue("My App");
            writer.WriteTableHeader("server");
            writer.WritePropertyName("host");
            writer.WriteStringValue("localhost");
            writer.WritePropertyName("ports");
            writer.WriteStartArray();
            writer.WriteIntegerValue(8080);
            writer.WriteIntegerValue(8081);
            writer.WriteEndArray();
            writer.WriteArrayOfTablesHeader("products");
            writer.WritePropertyName("name");
            writer.WriteStringValue("Hammer");
        }

        var toml = System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Equal("""
            title = "My App"
            [server]
            host = "localhost"
            ports = [8080, 8081]
            [[products]]
            name = "Hammer"

            """.ReplaceLineEndings("\n"), toml);
        #endregion
    }

    [Fact]
    public void Documentation_DatesAndTimes()
    {
        #region TomlSerializer_DatesAndTimes
        var meeting = new Meeting(new DateOnly(2026, 10, 29), new TimeOnly(9, 30), new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc));

        var toml = TomlSerializer.Serialize(meeting);
        Assert.Equal("""
            Day = 2026-10-29
            Start = 09:30:00
            CreatedAt = 2026-10-01T08:00:00Z

            """, toml);

        Assert.Equal(meeting, TomlSerializer.Deserialize<Meeting>(toml));
        #endregion
    }

    [Fact]
    public void Documentation_ExceptionLocation()
    {
        #region TomlException_Location
        var toml = """
            Host = "example.com"
            Port = "https"
            """;

        var options = new TomlSerializerOptions { SourceName = "server.toml" };
        var exception = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<ServerConfig>(toml, options));
        Assert.Equal("server.toml", exception.SourceName);
        Assert.Equal(2, exception.Line);
        Assert.Equal(8, exception.Column);
        #endregion
    }

    [Fact]
    public void Documentation_UntrustedInput()
    {
        #region TomlSerializerOptions_UntrustedInput
        var options = new TomlSerializerOptions
        {
            MaxInputLength = 64 * 1024, // characters for a string, bytes for a Stream
            MaxDepth = 16,
            UnmappedMemberHandling = TomlUnmappedMemberHandling.Disallow,
        };

        var toml = """
            Host = "example.com"
            Timeout = 30
            """;

        var success = TomlSerializer.TryDeserialize<ServerConfig>(toml, out var config, options);
        Assert.False(success); // Timeout is not a member of ServerConfig
        Assert.Null(config);
        #endregion
    }

    [Fact]
    public void Documentation_AllowHexEscapes()
    {
        #region TomlStringStylePreferences_AllowHexEscapes
        var value = new Dictionary<string, string> { ["prompt"] = "\u001B[1m>\u001B[0m" };

        // By default, control characters use \uXXXX escapes, which TOML 1.0 readers accept
        Assert.Equal("""
            prompt = "\u001B[1m>\u001B[0m"

            """, TomlSerializer.Serialize(value));

        // The TOML 1.1 escapes are shorter, but TOML 1.0 readers reject them
        var options = new TomlSerializerOptions
        {
            StringStylePreferences = new TomlStringStylePreferences { AllowHexEscapes = true },
        };
        Assert.Equal("""
            prompt = "\e[1m>\e[0m"

            """, TomlSerializer.Serialize(value, options));
        #endregion
    }

    [Fact]
    public void Documentation_EditDocumentAndKeepComments()
    {
        #region TomlTable_EditAndKeepComments
        var options = new TomlSerializerOptions { MetadataStore = new TomlMetadataStore() };
        var document = TomlSerializer.Deserialize<TomlTable>("""
            # Server settings
            [server]
            host = "localhost" # the public name
            port = 8080
            """, options)!;

        var server = (TomlTable)document["server"]!;
        server["port"] = 443L;

        var toml = TomlSerializer.Serialize(document, options);
        Assert.Equal("""
            # Server settings
            [server]
            host = "localhost" # the public name
            port = 443

            """, toml);
        #endregion
    }

    [Fact]
    public void Documentation_TomlDateTime()
    {
        #region TomlDateTime_Kind
        var table = TomlSerializer.Deserialize<TomlTable>("""
            released = 1979-05-27
            updated = 1979-05-27T07:32:00.50-07:00
            """)!;

        var released = (TomlDateTime)table["released"]!;
        Assert.Equal(TomlDateTimeKind.LocalDate, released.Kind);
        Assert.Equal("1979-05-27", released.ToString());

        var updated = (TomlDateTime)table["updated"]!;
        Assert.Equal(TomlDateTimeKind.OffsetDateTimeByNumber, updated.Kind);
        Assert.Equal(TimeSpan.FromHours(-7), updated.DateTime.Offset);
        Assert.Equal("1979-05-27T07:32:00.50-07:00", updated.ToString()); // The precision of the seconds is kept
        #endregion
    }
}

#region TomlSerializer_Meeting
public sealed record Meeting(DateOnly Day, TimeOnly Start, DateTime CreatedAt);
#endregion

#region TomlSerializer_Person
public sealed record Person(string Name, int Age);
#endregion

#region TomlSerializer_ArrayOfTables
public sealed class Config
{
    public Package[] Package { get; set; } = [];
}

public sealed class Package
{
    public string Name { get; set; } = "";
}
#endregion

#region TomlObjectCreationHandling_Populate
[TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
public sealed class ReleaserConfiguration
{
    public List<string> Channels { get; } = ["stable"];
}
#endregion

#region TomlSingleOrArray_Usage
public sealed class PackagingConfiguration
{
    [TomlSingleOrArray]
    [TomlPropertyName("rid")]
    public List<string> RuntimeIdentifiers { get; } = [];
}
#endregion

#region TomlFormattingAttributes_Usage
[TomlMappingOrder(TomlMappingOrderPolicy.Alphabetical)]
[TomlDottedKeyHandling(TomlDottedKeyHandling.Expand)]
public sealed class FormattedConfig
{
    [TomlTableArrayStyle(TomlTableArrayStyle.Headers)]
    public Package[] Package { get; set; } = [];

    [TomlInlineTable(TomlInlineTablePolicy.Always)]
    public Owner Owner { get; set; } = new();

    [TomlStringStyle(TomlStringStyle.Literal, PreferLiteralWhenNoEscapes = TomlBooleanPreference.True)]
    public string Description { get; set; } = "plain text";
}

public sealed class Owner
{
    public string Name { get; set; } = "";
}
#endregion

#region TomlAttributes_Usage
public sealed class DatabaseConfig
{
    [TomlRequired]
    public string Host { get; set; } = "";

    [TomlPropertyName("port_number")]
    public int Port { get; set; }

    [TomlIgnore]
    public string ConnectionString => $"{Host}:{Port}";
}

public sealed class Endpoint
{
    [TomlConstructor]
    public Endpoint(string host, int port)
    {
        Host = host;
        Port = port;
    }

    public string Host { get; }
    public int Port { get; }
}
#endregion

#region TomlLifecycleCallbacks_Usage
public sealed class ValidatedConfig : ITomlOnDeserialized
{
    public int Port { get; set; } = 8080;

    public void OnTomlDeserialized()
    {
        if (Port is < 1 or > 65535)
            throw new InvalidOperationException($"Invalid port: {Port}");
    }
}
#endregion

#region TomlConverter_Create
public sealed class UpperCaseStringConverter : TomlConverter<string>
{
    public override string Read(TomlReader reader) => reader.GetString().ToUpperInvariant();

    public override void Write(TomlWriter writer, string value) => writer.WriteStringValue(value.ToUpperInvariant());
}
#endregion

#region TomlConverter_Context
[TomlSourceGenerationOptions(Converters = [typeof(UpperCaseStringConverter)])]
[TomlSerializable(typeof(ServerConfig))]
internal sealed partial class ConverterContext : TomlSerializerContext;
#endregion

#region TomlStringEnumConverter_Enum
[TomlConverter(typeof(TomlStringEnumConverter))]
public enum LogLevel
{
    Information,
    [TomlStringEnumMemberName("warn")]
    Warning,
}
#endregion

#region TomlExtensionData_Usage
public sealed class ExtensibleConfig
{
    public string Name { get; set; } = "";

    [TomlExtensionData]
    public IDictionary<string, object?>? Extra { get; set; }
}
#endregion

#region TomlPolymorphism_Usage
[TomlPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[TomlDerivedType(typeof(Cat), "cat")]
[TomlDerivedType(typeof(Dog), "dog")]
public abstract class Animal
{
    public string Name { get; set; } = "";
}

public sealed class Cat : Animal
{
    public bool Indoor { get; set; }
}

public sealed class Dog : Animal
{
    public string Breed { get; set; } = "";
}
#endregion

#region TomlSerializerContext_Declare
[TomlSourceGenerationOptions(PropertyNamingPolicy = TomlKnownNamingPolicy.SnakeCaseLower)]
[TomlSerializable(typeof(ServerConfig))]
internal sealed partial class ServerContext : TomlSerializerContext;

public sealed class ServerConfig
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 8080;
}
#endregion
