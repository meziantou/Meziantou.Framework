using System.Text.Json.Nodes;
using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Tests;

public sealed class Toml11TomlTestInvalidFolderTests
{
    [Theory]
    [MemberData(nameof(ListToml11InvalidFolderExtensions))]
    public static void Toml11Extensions_Parse_Succeeds(string name)
    {
        var testCase = StandardTests.GetCase(name);
        var (inputName, toml) = (testCase.InputName, testCase.Toml!);
        StandardTests.AssertValidDocument(toml, inputName);

        using var document = TomlDocument.Parse(new MemoryStream(testCase.Bytes));
        Assert.Equal(TomlValueKind.Table, document.RootElement.ValueKind);
    }

    [Theory]
    [MemberData(nameof(ListToml11InvalidFolderExtensions))]
    public static void Toml11Extensions_UntypedModel_RoundtripsSemantics(string name)
    {
        var testCase = StandardTests.GetCase(name);
        var (inputName, toml) = (testCase.InputName, testCase.Toml!);
        var model = TomlSerializer.Deserialize<TomlTable>(toml)!;
        var tomlFromModel = TomlSerializer.Serialize(model);
        var model2 = TomlSerializer.Deserialize<TomlTable>(tomlFromModel)!;

        var json1 = ModelHelper.ToJson(model);
        var json2 = ModelHelper.ToJson(model2);
        Assert.True(JsonNode.DeepEquals(json1, json2), message: $"Untyped model must roundtrip semantics for {inputName}.");
    }

    [Fact]
    public static void MinuteOnlyOffsetDateTime_DeserializesToTomlDateTime()
    {
        var model = TomlSerializer.Deserialize<TomlTable>("no-secs = 1987-07-05T17:45Z")!;
        Assert.True(model.TryGetValue("no-secs", out var raw));
        Assert.NotNull(raw);
        var value = (TomlDateTime)raw!;

        Assert.Equal(TomlDateTimeKind.OffsetDateTimeByZ, value.Kind);
        Assert.Equal(17, value.DateTime.UtcDateTime.Hour);
        Assert.Equal(45, value.DateTime.UtcDateTime.Minute);
        Assert.Equal(0, value.DateTime.UtcDateTime.Second);
    }

    [Fact]
    public static void MinuteOnlyLocalDateTime_DeserializesToTomlDateTime()
    {
        var model = TomlSerializer.Deserialize<TomlTable>("no-secs = 1987-07-05T17:45")!;
        Assert.True(model.TryGetValue("no-secs", out var raw));
        Assert.NotNull(raw);
        var value = (TomlDateTime)raw!;

        Assert.Equal(TomlDateTimeKind.LocalDateTime, value.Kind);
        Assert.Equal(17, value.DateTime.DateTime.Hour);
        Assert.Equal(45, value.DateTime.DateTime.Minute);
        Assert.Equal(0, value.DateTime.DateTime.Second);
    }

    [Fact]
    public static void MinuteOnlyLocalTime_DeserializesToTomlDateTime()
    {
        var model = TomlSerializer.Deserialize<TomlTable>("no-secs = 17:45")!;
        Assert.True(model.TryGetValue("no-secs", out var raw));
        Assert.NotNull(raw);
        var value = (TomlDateTime)raw!;

        Assert.Equal(TomlDateTimeKind.LocalTime, value.Kind);
        Assert.Equal(17, value.DateTime.DateTime.Hour);
        Assert.Equal(45, value.DateTime.DateTime.Minute);
        Assert.Equal(0, value.DateTime.DateTime.Second);
    }

    [Fact]
    public static void BasicString_HexByteEscape_Deserializes()
    {
        var model = TomlSerializer.Deserialize<TomlTable>("answer = \"\\x33\"")!;
        Assert.True(model.TryGetValue("answer", out var raw));
        Assert.NotNull(raw);
        Assert.Equal("3", (string)raw!);
    }

    [Fact]
    public static void InlineTable_TrailingComma_Deserializes()
    {
        var model = TomlSerializer.Deserialize<TomlTable>("abc = { abc = 123, }")!;
        Assert.True(model.TryGetValue("abc", out var raw));
        Assert.NotNull(raw);
        var inline = (TomlTable)raw!;
        Assert.Equal(123L, (long)inline["abc"]!);
    }

    [Fact]
    public static void InlineTable_Multiline_Deserializes()
    {
        var model = TomlSerializer.Deserialize<TomlTable>("t = {a=1,\n b=2}\n")!;
        Assert.True(model.TryGetValue("t", out var raw));
        Assert.NotNull(raw);
        var inline = (TomlTable)raw!;
        Assert.Equal(1L, (long)inline["a"]!);
        Assert.Equal(2L, (long)inline["b"]!);
    }

    public static TheoryData<string> ListToml11InvalidFolderExtensions() => StandardTests.ListToml10OnlyInvalidFiles();
}
