using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml.Tests;

public sealed class TomlDocumentTests
{
    [Theory]
    [MemberData(nameof(StandardTests.ListTomlFiles), "valid", MemberType = typeof(StandardTests))]
    public void Parse_ValidTomlTestCases(string name)
    {
        var testCase = StandardTests.GetCase(name);
        using var document = TomlDocument.Parse(testCase.Bytes);
        StandardTests.AssertMatchesExpectedJson(testCase, ToTomlTestJson(document.RootElement));

        // The document is written back as TOML 1.0, with the same values
        var written = WriteToString(document.RootElement);
        using var reparsed = TomlDocument.Parse(written);
        StandardTests.AssertMatchesExpectedJson(testCase, ToTomlTestJson(reparsed.RootElement), written);

        // A clone does not depend on the document
        var clone = document.RootElement.Clone();
        StandardTests.AssertMatchesExpectedJson(testCase, ToTomlTestJson(clone));
    }

    [Theory]
    [MemberData(nameof(StandardTests.ListTomlFiles), "invalid", MemberType = typeof(StandardTests))]
    public void Parse_InvalidTomlTestCases(string name)
    {
        var testCase = StandardTests.GetCase(name);
        Assert.Throws<TomlException>(() => TomlDocument.Parse(testCase.Bytes).Dispose());
    }

    // The arrays of the document are created for a part of a large document, and grow while it is read
    [Fact]
    public void Parse_LargeDocument_FindsEveryKey()
    {
        const int KeyCount = 70_000;
        var builder = new StringBuilder();
        for (var i = 0; i < KeyCount; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"k{i} = {i}\n");
        }

        builder.Append("[table]\nlast = 'x'\n");
        using var document = TomlDocument.Parse(builder.ToString());

        Assert.Equal(KeyCount + 1, document.RootElement.GetPropertyCount());
        for (var i = 0; i < KeyCount; i += 997)
        {
            Assert.Equal(i, document.RootElement.GetProperty(FormattableString.Invariant($"k{i}")).GetInt64());
        }

        Assert.Equal(KeyCount - 1, document.RootElement.GetProperty(FormattableString.Invariant($"k{KeyCount - 1}")).GetInt64());
        Assert.Equal("x", document.RootElement.GetProperty("table").GetProperty("last").GetString());
        // A duplicate key is found among the keys of the grown arrays
        Assert.Throws<TomlException>(() => TomlDocument.Parse("k69999 = 0\n" + builder));
    }

    [Fact]
    public void TablesDefinedInParts_AreMerged()
    {
        using var document = TomlDocument.Parse("""
            [a]
            x = 1
            [b]
            y = 2
            [a.c]
            z = 3
            """);

        var a = document.RootElement.GetProperty("a");
        Assert.Equal(1, a.GetProperty("x").GetInt64());
        Assert.Equal(3, a.GetProperty("c").GetProperty("z").GetInt64());
        Assert.Equal(["x", "c"], a.EnumerateTable().Select(property => property.Name));
    }

    [Fact]
    public void ArrayOfTables()
    {
        using var document = TomlDocument.Parse("""
            [[fruit]]
            name = "apple"
            [fruit.physical]
            color = "red"
            [[fruit]]
            name = "banana"
            """);

        var fruits = document.RootElement.GetProperty("fruit"u8);
        Assert.True(fruits.IsArrayOfTables);
        Assert.Equal(2, fruits.GetArrayLength());
        Assert.Equal("red", fruits[0].GetProperty("physical").GetProperty("color").GetString());
        Assert.True(fruits[1].GetProperty("name").ValueEquals("banana"));
    }

    [Theory]
    [InlineData("a = 1\na = 2")]
    [InlineData("[a]\n[a]")]
    [InlineData("a = {b = 1}\n[a]")]
    [InlineData("a.b = 1\n[a]")]
    [InlineData("a = [1]\n[[a]]")]
    [InlineData("[a.b]\n[a]\nb.c = 1")]
    public void Redefinition_Throws(string toml)
    {
        var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
        Assert.Contains("already defined", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateKeys_LastWins()
    {
        using var document = TomlDocument.Parse("a = {x = 1}\nb = 2\na = {y = 3}\n", new TomlDocumentOptions { DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins });
        Assert.Equal(["a", "b"], document.RootElement.EnumerateTable().Select(property => property.Name));
        var a = document.RootElement.GetProperty("a");
        Assert.False(a.TryGetProperty("x", out _));
        Assert.Equal(3, a.GetProperty("y").GetInt64());
    }

    [Theory]
    [InlineData("a.b.c = 1\n", 2)]
    [InlineData("[a.b.c]\n", 2)]
    [InlineData("[[a]]\n[[a.b]]\n", 3)]
    [InlineData("[[a.b]]\n", 3)]
    [InlineData("[[a]]\n", 2)]
    [InlineData("x = {a.b.c = 1}\n", 3)]
    [InlineData("value = [[1]]\n", 2)]
    public void MaxDepth_Throws(string toml, int maxDepth)
    {
        var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(toml, new TomlDocumentOptions { MaxDepth = maxDepth }).Dispose());
        Assert.Contains($"maximum depth of {maxDepth}", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxInputLength_LongerInput_Throws()
    {
        const string Toml = "a = 'é'\n";
        var utf8 = Encoding.UTF8.GetBytes(Toml);
        var characters = new TomlDocumentOptions { MaxInputLength = Toml.Length - 1 };
        var bytes = new TomlDocumentOptions { MaxInputLength = utf8.Length - 1 };

        var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(Toml, characters).Dispose());
        Assert.Contains("characters", exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(TomlDocumentOptions.MaxInputLength), exception.Message, StringComparison.Ordinal);
        exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(utf8.AsMemory(), bytes).Dispose());
        Assert.Contains("bytes", exception.Message, StringComparison.Ordinal);
        Assert.Throws<TomlException>(() => TomlDocument.Parse(new MemoryStream(utf8), bytes).Dispose());
        await Assert.ThrowsAsync<TomlException>(async () => (await TomlDocument.ParseAsync(new MemoryStream(utf8), bytes, TestContext.Current.CancellationToken)).Dispose());
        Assert.Throws<TomlException>(() => Nodes.TomlTable.Parse(Toml, characters));

        using (var document = TomlDocument.Parse(Toml, characters with { MaxInputLength = Toml.Length }))
        {
            Assert.Equal("é", document.RootElement.GetProperty("a").GetString());
        }

        // The string limit counts characters, so the UTF-8 length of the document does not matter
        TomlDocument.Parse(Toml, bytes).Dispose();
        TomlDocument.Parse(utf8.AsMemory(), bytes with { MaxInputLength = utf8.Length }).Dispose();
        TomlDocument.Parse(new MemoryStream(utf8), bytes with { MaxInputLength = utf8.Length }).Dispose();
        (await TomlDocument.ParseAsync(new MemoryStream(utf8), bytes with { MaxInputLength = utf8.Length }, TestContext.Current.CancellationToken)).Dispose();
    }

    [Fact]
    public void MaxInputLength_EndlessStream_StopsReading()
    {
        using var stream = new EndlessStream();
        Assert.Throws<TomlException>(() => TomlDocument.Parse(stream, new TomlDocumentOptions { MaxInputLength = 100_000 }).Dispose());
        Assert.Equal(100_001, stream.BytesRead);
    }

    [Fact]
    public void MaxInputLength_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TomlDocumentOptions { MaxInputLength = -1 });
    }

    private sealed class EndlessStream : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer.AsSpan(offset, count).Fill((byte)'#');
            BytesRead += count;
            return count;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Error_ReportsTheLocation()
    {
        var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse("a = 1\né = 2\nb = 1\nb = 2", new TomlDocumentOptions { SourceName = "file.toml" }).Dispose());
        Assert.Equal(2, exception.Line);
        Assert.Equal(1, exception.Column);
        Assert.Equal("file.toml", exception.SourceName);

        exception = Assert.Throws<TomlException>(() => TomlDocument.Parse("a = 'é'\nb = 1\nb = 2").Dispose());
        Assert.Equal(3, exception.Line);
        Assert.Equal(1, exception.Column);
        Assert.Equal(14, exception.Offset);
    }

    [Fact]
    public void GetSourceSpan()
    {
        using var document = TomlDocument.Parse("a = 1\nb = \"é\"");
        var span = document.RootElement.GetProperty("b").GetSourceSpan()!.Value;
        Assert.Equal(1, span.Start.Line);
        Assert.Equal(4, span.Start.Column);
        Assert.Equal(6, span.End.Column);
    }

    [Theory]
    [InlineData("[[a]]  # 𝔂")]
    [InlineData("[a] # 𝓪𝔂")]
    public void GetSourceSpan_HeaderEndsWithCharacterOutsideBmp(string text)
    {
        using var document = TomlDocument.Parse("x = 1\n" + text + "\nb = 1");
        var element = document.RootElement.GetProperty("a");
        if (element.ValueKind is TomlValueKind.Array)
        {
            element = element[0];
        }

        var span = element.GetSourceSpan()!.Value;
        Assert.Equal(text, element.GetRawText());
        Assert.Equal(6, span.Start.Offset);
        Assert.Equal(text.Length, span.Length);
        Assert.Equal(1, span.End.Line);
        Assert.Equal(text.Length - 1, span.End.Column);
    }

    [Fact]
    public void Dispose_ElementsCannotBeUsed()
    {
        var document = TomlDocument.Parse("a = 1");
        var root = document.RootElement;
        var clone = root.Clone();
        document.Dispose();
        Assert.Throws<ObjectDisposedException>(() => root.GetProperty("a"));
        Assert.Equal(1, clone.GetProperty("a").GetInt64());
    }

    [Fact]
    public void Parse_Stream()
    {
        using var document = TomlDocument.Parse(new MemoryStream("a = 'b'"u8.ToArray()));
        Assert.Equal("b", document.RootElement.GetProperty("a").GetString());
    }

    [Fact]
    public void Parse_UnpairedSurrogate_Throws()
    {
        Assert.Throws<TomlException>(() => TomlDocument.Parse("a = '\uD800'").Dispose());
    }

    [Fact]
    public void WriteTo_WritesToml10()
    {
        using var document = TomlDocument.Parse("""
            a.b = 1
            t = 07:30
            s = "\e\x41"
            i = {
              x = 1,
            }
            [c]
            d = 0xff
            """);

        Assert.Equal("""
            t = 07:30:00
            s = "\u001BA"
            i = {x = 1}
            [a]
            b = 1
            [c]
            d = 0xff

            """.ReplaceLineEndings("\n"), WriteToString(document.RootElement));
    }

    internal static string WriteToString(TomlElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal static JsonNode ToTomlTestJson(TomlElement element)
    {
        switch (element.ValueKind)
        {
            case TomlValueKind.Table:
            {
                var json = new JsonObject();
                foreach (var property in element.EnumerateTable().OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    json.Add(property.Name, ToTomlTestJson(property.Value));
                }

                return json;
            }

            case TomlValueKind.Array:
                return new JsonArray([.. element.EnumerateArray().Select(ToTomlTestJson)]);
            case TomlValueKind.String:
                return Typed("string", element.GetString());
            case TomlValueKind.Integer:
                return Typed("integer", element.GetInt64().ToString(CultureInfo.InvariantCulture));
            case TomlValueKind.Float:
                var value = element.GetDouble();
                return Typed("float", value == 0.0 ? "0" : TomlFormatHelper.ToString(value));
            case TomlValueKind.Boolean:
                return Typed("bool", element.GetBoolean() ? "true" : "false");
            default:
                var kind = element.ValueKind switch
                {
                    TomlValueKind.OffsetDateTime => "datetime",
                    TomlValueKind.LocalDateTime => "datetime-local",
                    TomlValueKind.LocalDate => "date-local",
                    _ => "time-local",
                };
                return Typed(kind, element.GetTomlDateTime().ToString());
        }

        static JsonObject Typed(string type, string value) => new() { ["type"] = type, ["value"] = value };
    }
}
