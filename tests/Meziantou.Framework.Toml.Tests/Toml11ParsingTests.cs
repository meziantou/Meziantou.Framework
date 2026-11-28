using System.Text;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

public sealed class Toml11ParsingTests
{
    [Fact]
    public void Documentation_ReadToml11AndWriteToml10()
    {
        #region TomlSerializer_Toml11
        var document = TomlSerializer.Deserialize<TomlTable>("""
            # TOML 1.1: an inline table can span lines and end with a comma
            server = {
              host = "localhost",
              port = 8080,
            }
            title = "\e[1mMy App\e[0m" # the TOML 1.1 \e escape
            start = 07:30 # the seconds are optional
            """)!;

        var server = (TomlTable)document["server"]!;
        Assert.Equal(8080L, server["port"]);
        Assert.Equal("\u001B[1mMy App\u001B[0m", document["title"]);
        Assert.Equal("07:30:00", document["start"]!.ToString());

        // The output uses no TOML 1.1 syntax, so TOML 1.0 readers can read it
        Assert.Equal("""
            server = {host = "localhost", port = 8080}
            title = "\u001B[1mMy App\u001B[0m"
            start = 07:30:00

            """, TomlSerializer.Serialize(document));
        #endregion
    }
    [Fact]
    public void InlineTable_MultilineWithCommentsAndTrailingComma_IsAccepted()
    {
        var toml =
            """
            a = {
              b = 1, # comment
              c = 2,
            }
            """;

        var result = TomlSerializer.Deserialize<object>(toml);
        Assert.IsType<TomlTable>(result);

        var table = (TomlTable)result!;
        Assert.IsType<TomlTable>(table["a"]);

        var inline = (TomlTable)table["a"]!;
        Assert.Equal(1L, inline["b"]);
        Assert.Equal(2L, inline["c"]);
    }

    [Theory]
    [InlineData("a = {b =\n1}\n")]
    [InlineData("a = {b = # comment\n1}\n")]
    [InlineData("a = {b = 1, c =\r\n2}\n")]
    [InlineData("a = {b\n= 1}\n")]
    public void InlineTable_NewlineInsideKeyValuePair_IsRejected(string toml)
    {
        Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
        Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<TomlTable>(toml));
        Assert.Throws<TomlException>(() => Utf8TomlReaderTests.ReadAll(Encoding.UTF8.GetBytes(toml), default));
    }

    [Theory]
    [InlineData("\uFEFFa = 1\n", new[] { "a" })]
    [InlineData("\uFEFF", new string[0])]
    [InlineData("\uFEFF# comment\n[t]\n", new[] { "t" })]
    [InlineData("a = 1\n", new[] { "a" })]
    public void ByteOrderMark_IsSkipped(string toml, string[] expectedKeys)
    {
        using var document = TomlDocument.Parse(toml);
        Assert.Equal(expectedKeys, document.RootElement.EnumerateTable().Select(property => property.Name));

        using var documentFromStream = TomlDocument.Parse(new MemoryStream(Encoding.UTF8.GetBytes(toml)));
        Assert.Equal(expectedKeys, documentFromStream.RootElement.EnumerateTable().Select(property => property.Name));
    }

    [Theory]
    [InlineData("[a\nb=1")]
    [InlineData("[a\r\nb=1\r\n")]
    [InlineData("a = \nb = 2\n")]
    [InlineData("a b c = 1\n")]
    [InlineData("= 1\n[t]]\n")]
    [InlineData("a = [1 2]\n")]
    [InlineData("a = {b = 1 c = 2}\n")]
    [InlineData("a = 1 2 3\nb = \"x")]
    [InlineData("[[t]\n")]
    [InlineData("a.=1\n")]
    public void InvalidSyntax_Throws(string toml)
    {
        Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
        Assert.Throws<TomlException>(() => Utf8TomlReaderTests.ReadAll(Encoding.UTF8.GetBytes(toml), default));
    }

    [Fact]
    public void LocalTime_MinuteOnly_IsAccepted()
    {
        var reader = TomlReader.Create("t = 07:32\n");
        Assert.True(reader.Read()); // StartDocument
        Assert.True(reader.Read()); // StartTable
        Assert.True(reader.Read()); // PropertyName
        Assert.Equal("t", reader.PropertyName);
        Assert.True(reader.Read()); // DateTime
        Assert.Equal(TomlTokenType.DateTime, reader.TokenType);
        var value = reader.GetTomlDateTime();
        Assert.Equal(TomlDateTimeKind.LocalTime, value.Kind);
    }

    [Fact]
    public void LocalDateTime_MinuteOnly_IsAccepted()
    {
        var reader = TomlReader.Create("dt = 1979-05-27T07:32\n");
        Assert.True(reader.Read()); // StartDocument
        Assert.True(reader.Read()); // StartTable
        Assert.True(reader.Read()); // PropertyName
        Assert.Equal("dt", reader.PropertyName);
        Assert.True(reader.Read()); // DateTime
        var value = reader.GetTomlDateTime();
        Assert.Equal(TomlDateTimeKind.LocalDateTime, value.Kind);
    }

    [Fact]
    public void BasicString_ByteAndEscapeEscapes_AreDecoded()
    {
        var reader = TomlReader.Create("s = \"A\\e\\x41\"\n");
        reader.Read(); // StartDocument
        reader.Read(); // StartTable
        reader.Read(); // PropertyName
        reader.Read(); // String
        Assert.Equal("A\u001BA", reader.GetString());
    }

    [Fact]
    public void BasicString_InvalidByteEscape_ThrowsWithLocation()
    {
        var options = new TomlSerializerOptions { RootValueHandling = TomlRootValueHandling.WrapInRootKey };
        var ex = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<string>("value = \"\\x0\"\n", options));
        Assert.NotNull(ex);
        Assert.NotNull(ex!.Span);
        Assert.Contains("(1,", ex.Message);
    }

    [Fact]
    public void Utf8TomlReader_EscapedString_ValueSpanIsNotDecoded()
    {
        var reader = new Utf8TomlReader("s = \"A\\e\\x41\"\n"u8);
        while (reader.Read())
        {
            if (reader.TokenType == Utf8TomlTokenType.String)
            {
                Assert.True(reader.ValueIsEscaped);
                Assert.Equal("A\\e\\x41", Encoding.UTF8.GetString(reader.ValueSpan));
                Assert.Equal("A\u001BA", reader.GetString());
                return;
            }
        }

        Assert.Fail("Expected a string token.");
    }

    [Fact]
    public void TomlDocument_EscapedString_IsDecoded()
    {
        using var document = TomlDocument.Parse("s = \"A\\e\\x41\"\n");

        var value = document.RootElement.GetProperty("s");
        Assert.Equal(TomlValueKind.String, value.ValueKind);
        Assert.Equal("A\u001BA", value.GetString());
        Assert.True(value.ValueEquals("A\u001BA"));
    }
}
