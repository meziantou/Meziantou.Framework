using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Nodes;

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

    // The message contains the key as it is written, from the start of the dotted key or of the header
    [Theory]
    [InlineData("a.b = 1\na.b = 2", "a.b", 2, 3, "(1,3)")]
    [InlineData("a . \"b c\" = 1\n  a.'b c' = 2", "a.'b c'", 2, 5, "(1,5)")]
    [InlineData("\"\\u0061\".b.c = 1\na.b = 2", "a.b", 2, 3, "(1,10)")]
    [InlineData("a.b = 1\na.b.c = 2", "a.b", 2, 3, "(1,3)")]
    [InlineData("[ x . \"y\" ]\n[x.y]", "x.y", 2, 4, "(1,7)")]
    [InlineData("x.y = 1\n[x.y.z]", "x.y", 2, 4, "(1,3)")]
    [InlineData("[x]\ny = [1]\n[[ x.y ]]", "x.y", 3, 6, "(2,1)")]
    [InlineData("t = { 'é'.b = 1, 'é'.b = 2 }", "'é'.b", 1, 22, "(1,11)")]
    public void Redefinition_ReportsTheKeyAndItsLocation(string toml, string key, int line, int column, string existingLocation)
    {
        foreach (var parse in new Action[] { () => TomlDocument.Parse(toml).Dispose(), () => TomlDocument.Parse(Encoding.UTF8.GetBytes(toml).AsMemory()).Dispose(), () => Nodes.TomlTable.Parse(toml) })
        {
            var exception = Assert.Throws<TomlException>(parse);
            Assert.Contains($"`{key}` is already defined at {existingLocation}", exception.Message, StringComparison.Ordinal);
            Assert.Equal(line, exception.Line);
            Assert.Equal(column, exception.Column);
        }
    }

    // Keys of every length, which differ by one byte or by their table
    [Fact]
    public void Keys_ThatDifferByOneByte_AreDifferent()
    {
        var expected = new List<string>();
        for (var length = 1; length <= 40; length++)
        {
            expected.Add(new string('a', length));
            for (var i = 0; i < length; i++)
            {
                expected.Add(new string('a', i) + "b" + new string('a', length - i - 1));
            }
        }

        var table = string.Concat(expected.Select((key, index) => FormattableString.Invariant($"{key} = {index}\n")));
        using var document = TomlDocument.Parse(table + "[t]\n" + table);

        foreach (var element in new[] { document.RootElement, document.RootElement.GetProperty("t") })
        {
            Assert.Equal(expected, element.EnumerateTable().Select(property => property.Name).Where(name => name != "t"));
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.Equal(i, element.GetProperty(expected[i]).GetInt64());
            }
        }
    }

    // The names of the keys are shared between the tables of a tree
    [Fact]
    public void Tree_TablesWithTheSameKeys_KeepTheirNamesAndTheirOrder()
    {
        string[] names = ["name", "nbme", "ncme", "é", "日本語", "a b", "x", new string('k', 300), new string('k', 299) + "l", "with\"quote", "", "port", "pont", "post"];
        const int TableCount = 100;
        var builder = new StringBuilder();
        for (var i = 0; i < TableCount; i++)
        {
            builder.Append("[[items]]\n");
            for (var j = 0; j < names.Length; j++)
            {
                var name = names[(i + j) % names.Length];
                builder.Append(CultureInfo.InvariantCulture, $"\"{name.Replace("\"", "\\\"", StringComparison.Ordinal)}\" = {i}\n");
            }
        }

        var toml = builder.ToString();
        using var document = TomlDocument.Parse(toml);
        var fromElement = Nodes.TomlNode.Create(document.RootElement);
        var table = Nodes.TomlTable.Parse(toml);
        Assert.True(Nodes.TomlNode.DeepEquals(table, fromElement));

        var items = table["items"]!.AsTableArray();
        Assert.HasCount(TableCount, items);
        for (var i = 0; i < TableCount; i++)
        {
            Assert.Equal(Enumerable.Range(0, names.Length).Select(j => names[(i + j) % names.Length]), items[i].Select(property => property.Key));
        }
    }

    [Fact]
    public void Parse_InvalidUtf8_ReportsTheLocation()
    {
        byte[] utf8 = [.. "a = 'é'\nb = \"x"u8, 0xC3, (byte)'"'];
        var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(utf8.AsMemory()).Dispose());
        Assert.Contains("not valid UTF-8", exception.Message, StringComparison.Ordinal);
        Assert.Equal(2, exception.Line);
        Assert.Equal(7, exception.Column);
        Assert.Throws<TomlException>(() => TomlDocument.Parse(new MemoryStream(utf8)).Dispose());
        Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<Dictionary<string, object>>(utf8));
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
    [InlineData("value = [1, [2, [3]]]\n", 3)]
    [InlineData("value = [[{ a = [1] }]]\n", 4)]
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

    [Theory]
    [InlineData("[[a]]", "[{}]")]
    [InlineData("[[a]]  # comment\nx = 1", "[{x = 1}]")]
    [InlineData("[[a]]\nx = 1\n\n[[a]]\nx = 0x2 # comment\ny.z = 'b'\n\n[[a]]", "[{x = 1}, {x = 0x2, y = {z = 'b'}}, {}]")]
    [InlineData("[[a]]\nx = 1\n[a.b]\ny = 2\n[a.b.c]\n[[a]]\n[a.b]\ny = 3", "[{x = 1, b = {y = 2, c = {}}}, {b = {y = 3}}]")]
    [InlineData("[[a]]\n[[a.b]]\nx = 1\n[[a.b]]\nx = 2\n[[a]]\n[[a.b]]\nx = 3", "[{b = [{x = 1}, {x = 2}]}, {b = [{x = 3}]}]")]
    [InlineData("[[a]]\n\"k\\x41\" = \"\\e\"\nt = 07:30\ni = [\n  1, # comment\n  { b = 2, },\n]", "[{kA = \"\\u001B\", t = 07:30:00, i = [1, {b = 2}]}]")]
    [InlineData("a = [ {x = 1} , {x=2}, # comment\n]", "[ {x = 1} , {x=2}, # comment\n]")]
    public void ToString_Array(string toml, string expected)
    {
        using var document = TomlDocument.Parse(toml);
        var element = document.RootElement.GetProperty("a");
        Assert.Equal(expected, element.ToString());

        using var reloaded = TomlDocument.Parse("a = " + element);
        Assert.Equal(element.GetArrayLength(), reloaded.RootElement.GetProperty("a").GetArrayLength());
    }

    [Fact]
    public void ToString_ArrayOfTables_KeepsTheRawText()
    {
        using var document = TomlDocument.Parse("[[a]] # first\nx = 1\n[[a]] # second\nx = 2");
        var element = document.RootElement.GetProperty("a");
        Assert.Equal("[[a]] # first", element.GetRawText());
        Assert.Equal("x = 2\n", element[1].ToString());
    }

    [Fact]
    public void ToString_ArrayOfTables_DeeperThanTheDefaultMaxDepth()
    {
        var value = new string('[', 100) + "1" + new string(']', 100);
        using var document = TomlDocument.Parse("[[a]]\nx = " + value, new TomlDocumentOptions { MaxDepth = 200 });
        Assert.Equal("[{x = " + value + "}]", document.RootElement.GetProperty("a").ToString());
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

    [Fact]
    public void Parse_LastWins_ReplacesTheValueAtItsPosition()
    {
        using var document = TomlDocument.Parse("a = 1\nb = {x = 1, y = {z = 2}}\nc = 3\nb = {y = 4, w = 5}\nc = [6, 7]\nc = 8\n", new TomlDocumentOptions { DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins });

        var root = document.RootElement;
        Assert.Equal(["a", "b", "c"], root.EnumerateTable().Select(property => property.Name));
        var b = root.GetProperty("b");
        Assert.Equal(["y", "w"], b.EnumerateTable().Select(property => property.Name));
        Assert.Equal(2, b.GetPropertyCount());
        Assert.False(b.TryGetProperty("x", out _));
        Assert.Equal(4, b.GetProperty("y").GetInt64());
        Assert.Equal(5, b.GetProperty("w").GetInt64());
        Assert.Equal(8, root.GetProperty("c").GetInt64());
        Assert.Equal("a = 1\nb = {y = 4, w = 5}\nc = 8\n", WriteToString(root).ReplaceLineEndings("\n"));
    }

    // The keys of a small table are compared with each other, and the ones of a larger table are in a hash table
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(100)]
    public void Keys_AroundTheLimitOfTheLinearSearch(int count)
    {
        // The keys have the same length, first, middle and last characters. Some of them are written with an escape sequence.
        static string Name(int i) => FormattableString.Invariant($"k{i:000}-{i:000}k");
        static string Key(int i) => i % 3 == 0 ? "\"\\u006B" + Name(i)[1..] + "\"" : Name(i);
        var pairs = Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"{Key(i)} = {i}")).ToArray();
        string[] documents =
        [
            "[t]\n" + string.Join('\n', pairs) + "\n",
            "t = { " + string.Join(", ", pairs) + " }\n",
            string.Concat(pairs.Select(pair => "t." + pair + "\n")),
            string.Concat(Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"[t.{Key(i)}]\n"))),
        ];

        foreach (var toml in documents)
        {
            using var document = TomlDocument.Parse(toml);
            foreach (var root in new[] { document.RootElement, document.RootElement.Clone() })
            {
                var table = root.GetProperty("t");
                Assert.Equal(Enumerable.Range(0, count).Select(Name), table.EnumerateTable().Select(property => property.Name));
                for (var i = 0; i < count; i++)
                {
                    Assert.True(table.TryGetProperty(Name(i), out var value));
                    Assert.True(value.ValueKind == TomlValueKind.Table || value.GetInt64() == i);
                }

                Assert.False(table.TryGetProperty(Name(count), out _));
                Assert.False(root.TryGetProperty(Name(0), out _));
            }
        }

        // Each key is found when it is defined again, whether it is written with an escape sequence or not
        for (var i = 0; i < count; i++)
        {
            foreach (var key in new[] { Name(i), "\"" + Name(i)[..^1] + "\\x6B\"" })
            {
                var table = "[t]\n" + string.Join('\n', pairs) + FormattableString.Invariant($"\n{key} = -1\n");
                var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(table));
                Assert.Equal(count + 2, exception.Line);
                Assert.Contains(FormattableString.Invariant($"is already defined at ({i + 2},1)"), exception.Message);

                using var lastWins = TomlDocument.Parse(table, new TomlDocumentOptions { DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins });
                Assert.Equal(count, lastWins.RootElement.GetProperty("t").GetPropertyCount());
                Assert.Equal(-1, lastWins.RootElement.GetProperty("t").GetProperty(Name(i)).GetInt64());

                // The value of a duplicate key is not read before the error
                Assert.Contains("is already defined", Assert.Throws<TomlException>(() => TomlDocument.Parse(table.Replace("= -1", "= nope", StringComparison.Ordinal))).Message);
            }
        }
    }

    [Theory]
    [InlineData(16, 16)]
    [InlineData(16, 17)]
    [InlineData(17, 16)]
    [InlineData(17, 17)]
    [InlineData(40, 3)]
    [InlineData(3, 40)]
    public void Parse_LastWins_ReplacedInlineTables_AroundTheLimitOfTheLinearSearch(int previousCount, int count)
    {
        static string Table(string prefix, int count) => "{ " + string.Join(", ", Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"{prefix}{i} = {i}"))) + " }";
        var toml = $"t = {Table("a", previousCount)}\nt = {Table("b", count)}\nt = {Table("a", count)}\n";
        using var document = TomlDocument.Parse(toml, new TomlDocumentOptions { DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins });
        var table = document.RootElement.GetProperty("t");
        Assert.Equal(count, table.GetPropertyCount());
        for (var i = 0; i < Math.Max(previousCount, count); i++)
        {
            Assert.Equal(i < count, table.TryGetProperty(FormattableString.Invariant($"a{i}"), out _));
            Assert.False(table.TryGetProperty(FormattableString.Invariant($"b{i}"), out _));
        }
    }

    [Fact]
    public void Arrays_OfEveryKindOfElement()
    {
        const string Toml = "a = [ # comment\n  1, 'x',\r\n\t[], [[true ] ,\n], # comment ]\n  { b = [2, { c = [3] }], d = 4 }, {}, [{}], 07:32:00\n]\ne = { f = [], g = [5,], h = 6 }\ni = 7\n";
        using var document = TomlDocument.Parse(Toml);
        var array = document.RootElement.GetProperty("a");
        Assert.Equal(["1", "'x'", "[]", "[[true ] ,\n]", "{ b = [2, { c = [3] }], d = 4 }", "{}", "[{}]", "07:32:00"], array.EnumerateArray().Select(item => item.GetRawText()));
        Assert.Equal("[2, { c = [3] }]", array[4].GetProperty("b").GetRawText());
        Assert.Equal(3, array[4].GetProperty("b")[1].GetProperty("c")[0].GetInt64());
        Assert.Equal(6, document.RootElement.GetProperty("e").GetProperty("h").GetInt64());
        Assert.Equal(7, document.RootElement.GetProperty("i").GetInt64());

        var root = TomlTable.Parse(Toml);
        AssertParents(root);
        Assert.Equal("a = [1, \"x\", [], [[true]], {b = [2, {c = [3]}], d = 4}, {}, [{}], 07:32:00]\ne = {f = [], g = [5], h = 6}\ni = 7\n", root.ToTomlString().ReplaceLineEndings("\n"));

        static void AssertParents(TomlNode node)
        {
            IEnumerable<TomlNode> children = node switch
            {
                TomlTable table => ((IEnumerable<KeyValuePair<string, TomlNode>>)table).Select(item => item.Value),
                TomlArray array => array,
                _ => [],
            };
            foreach (var child in children)
            {
                Assert.Same(node, child.Parent);
                AssertParents(child);
            }
        }
    }

    // The rows of the document are moved to a larger array while the elements are read
    [Fact]
    public void Arrays_WithMoreElementsThanEstimated()
    {
        var toml = "a = [" + string.Concat(Enumerable.Repeat("1,", 5000)) + string.Concat(Enumerable.Repeat("[],", 5000)) + "[2]]\n";
        using var document = TomlDocument.Parse(toml);
        var items = document.RootElement.GetProperty("a").EnumerateArray().ToList();
        Assert.HasCount(10_001, items);
        Assert.All(items.Take(5000), item => Assert.Equal(1, item.GetInt64()));
        Assert.All(items.Skip(5000).Take(5000), item => Assert.Equal("[]", item.GetRawText()));
        Assert.Equal(2, items[^1][0].GetInt64());
    }

    [Theory]
    [InlineData("a = [1 2]", 1, 8, "Expecting `,` or `]` after a value of an array")]
    [InlineData("a = [1,\n,2]", 2, 1, "Expecting a value or `]` in the array")]
    [InlineData("a = [,]", 1, 6, "Expecting a value or `]` in the array")]
    [InlineData("a = [[1],\n [2}]", 2, 4, "Expecting `,` or `]` after a value of an array")]
    [InlineData("a = [[1]", 1, 9, "Expecting `]` to close the array")]
    [InlineData("a = [1, # c", 1, 12, "Expecting `]` to close the array")]
    [InlineData("a = [1, =]", 1, 9, "Expecting a value")]
    [InlineData("a = [[1]] 2", 1, 11, "Expecting a new line")]
    [InlineData("a = [{ b = [1] ]", 1, 16, "Expecting `,` or `}` after a value of an inline table")]
    [InlineData("a = [1979-05-27 7]", 1, 6, "Unable to parse the date time/offset")]
    public void Arrays_InvalidSyntax_ReportsTheLocation(string toml, int line, int column, string message)
    {
        var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
        Assert.Equal((line, column), (exception.Line, exception.Column));
    }

    // The arrays of a parsed document can be enumerated and changed like the ones that are created by code
    [Fact]
    public void Tree_ArraysOfAParsedDocument_CanBeChanged()
    {
        const string Toml = "a = [1, 2, 3]\nempty = []\n[[t]]\nx = 1\n[[t]]\nx = 2\n";
        var root = TomlTable.Parse(Toml);
        var array = (TomlArray)root["a"]!;
        Assert.Throws<ArgumentOutOfRangeException>(() => array[3]);
        Assert.Equal([1L, 2L, 3L], array.Select(item => (long)item));
        Assert.Throws<ArgumentOutOfRangeException>(() => array[-1]);
        var first = array[0];
        array.Add(4);
        array.Insert(0, 0);
        Assert.Equal(1, array.IndexOf(first));
        Assert.True(array.Remove(first));
        Assert.Null(first.Parent);
        array[0] = 5;
        array.RemoveAt(1);
        Assert.Equal([5L, 3L, 4L], array.Select(item => (long)item));
        Assert.All(array, item => Assert.Same(array, item.Parent));
        array.Clear();
        Assert.Empty(array);

        var empty = (TomlArray)root["empty"]!;
        Assert.Empty(empty);
        empty.Add("x");
        Assert.Single(empty);

        var tables = (TomlTableArray)root["t"]!;
        var copy = new TomlTable[2];
        tables.CopyTo(copy, 0);
        Assert.Same(tables[1], copy[1]);
        tables[0] = new TomlTable { ["x"] = 3 };
        Assert.Null(copy[0].Parent);
        tables.Add(new TomlTable { ["x"] = 4 });
        Assert.Equal([3L, 2L, 4L], tables.Select(table => (long)table["x"]!));

        // A change during an enumeration is reported
        var other = (TomlArray)TomlTable.Parse(Toml)["a"]!;
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var item in other)
            {
                other.Add(1);
            }
        });
    }

    [Fact]
    public async Task Tree_ArraysOfAParsedDocument_CanBeReadConcurrently()
    {
        for (var iteration = 0; iteration < 100; iteration++)
        {
            var array = (TomlArray)TomlTable.Parse("a = [1, 2, 3, 4]\n")["a"]!;
            using var barrier = new Barrier(4);
            var sums = await Task.WhenAll(Enumerable.Range(0, 4).Select(reader => Task.Factory.StartNew(() =>
            {
                barrier.SignalAndWait();
                var sum = 0L;
                if (reader % 2 == 0)
                {
                    foreach (var item in array)
                    {
                        sum += (long)item;
                    }
                }
                else
                {
                    for (var i = 0; i < array.Count; i++)
                    {
                        sum += (long)array[i];
                    }
                }

                return sum;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
            Assert.Equal([10L, 10L, 10L, 10L], sums);
        }
    }

    // The keys of a replaced inline table are removed from the hash table, whether it grows after that or not
    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(3_000)]
    public void Parse_LastWins_ReplacedInlineTables_DoNotKeepTheirKeys(int count)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"t = {{ a{i} = 1, common = {i}, b{i} = {{ common = 0 }} }}\n");
        }

        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"k{i} = {i}\n");
        }

        using var document = TomlDocument.Parse(builder.ToString(), new TomlDocumentOptions { DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins });
        foreach (var root in new[] { document.RootElement, document.RootElement.Clone() })
        {
            Assert.Equal(count + 1, root.GetPropertyCount());
            var table = root.GetProperty("t");
            Assert.Equal(3, table.GetPropertyCount());
            Assert.Equal(count - 1, table.GetProperty("common").GetInt64());
            for (var i = 0; i < count; i++)
            {
                Assert.Equal(i == count - 1, table.TryGetProperty(FormattableString.Invariant($"a{i}"), out _));
                Assert.Equal(i == count - 1, table.TryGetProperty(FormattableString.Invariant($"b{i}"), out _));
                Assert.Equal(i, root.GetProperty(FormattableString.Invariant($"k{i}")).GetInt64());
            }
        }
    }

    // It took minutes when a replacement walked the previous keys of the table
    [Fact]
    public void Parse_LastWins_ManyKeysAndReplacements()
    {
        const int Count = 200_000;
        var builder = new StringBuilder();
        for (var i = 0; i < Count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"k{i} = 0\n");
        }

        for (var i = 0; i < Count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"k{Count - 1} = {i}\n");
        }

        using var document = TomlDocument.Parse(builder.ToString(), new TomlDocumentOptions { DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins });
        Assert.Equal(Count, document.RootElement.GetPropertyCount());
        Assert.Equal(Count - 1, document.RootElement.GetProperty(FormattableString.Invariant($"k{Count - 1}")).GetInt64());
    }

    // The columns are counted from the previous position of the same line, in both directions
    [Fact]
    public void GetSourceSpan_LongLine()
    {
        const int Count = 1000;
        var toml = "first = 'é'\nvalues = [" + string.Concat(Enumerable.Repeat("'é😀', ", Count)) + "]\nlast = 1";
        using var document = TomlDocument.Parse(toml);
        var values = document.RootElement.GetProperty("values");
        var elements = values.EnumerateArray().ToArray();
        var lineStart = toml.IndexOf("values", StringComparison.Ordinal);
        var random = new Random(42);
#pragma warning disable CA5394 // Random is an insecure random number generator
        int[] indexes = [.. Enumerable.Range(0, Count), .. Enumerable.Range(0, Count).Reverse(), .. Enumerable.Range(0, Count).Select(_ => random.Next(Count))];
#pragma warning restore CA5394
        foreach (var index in indexes)
        {
            var span = elements[index].GetSourceSpan()!.Value;
            var column = "values = [".Length + (index * "'é😀', ".Length);
            Assert.Equal(1, span.Start.Line);
            Assert.Equal(column, span.Start.Column);
            Assert.Equal(lineStart + column, span.Start.Offset);
            Assert.Equal(1, span.End.Line);
            Assert.Equal(column + "'é😀".Length, span.End.Column);
        }

        Assert.Equal(2, document.RootElement.GetProperty("last").GetSourceSpan()!.Value.Start.Line);
        Assert.Equal("last = ".Length, document.RootElement.GetProperty("last").GetSourceSpan()!.Value.Start.Column);
        Assert.Equal(8, document.RootElement.GetProperty("first").GetSourceSpan()!.Value.Start.Column);
    }

    // The pool detects an array that is returned twice only by chance, so the arrays rented after are compared
    [Fact]
    public void Dispose_Concurrently_ReturnsTheArraysOnce()
    {
        var utf8 = Encoding.UTF8.GetBytes("a = 1\nb = [1, 2]\n");
        for (var i = 0; i < 1000; i++)
        {
            var document = TomlDocument.Parse(new MemoryStream(utf8));
            Parallel.Invoke(document.Dispose, document.Dispose, document.Dispose);
            Assert.Throws<ObjectDisposedException>(() => document.RootElement.GetPropertyCount());
        }

        var arrays = Enumerable.Range(0, 100).Select(_ => ArrayPool<byte>.Shared.Rent(utf8.Length)).ToArray();
        Assert.HasCount(arrays.Length, arrays.Distinct(ReferenceEqualityComparer.Instance));
    }

    [Fact]
    public void PooledArrays_DoNotKeepTheText()
    {
        var password = Guid.NewGuid().ToString();
        var toml = "password = '" + password + "'\nescaped = \"" + password + "\\n\"\n\"" + password + "\\n\" = 1\n";
        var utf8 = Encoding.UTF8.GetBytes(toml);
        AssertNotInPool(() => TomlDocument.Parse(toml).Dispose());
        AssertNotInPool(() => TomlDocument.Parse(new MemoryStream(utf8)).Dispose());
        AssertNotInPool(() => TomlSerializer.Deserialize<Dictionary<string, object>>(toml));
        AssertNotInPool(() => TomlSerializer.Deserialize<Dictionary<string, object>>(new MemoryStream(utf8)));
        AssertNotInPool(() => TomlSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { ["password"] = password, [password + "\n"] = password + "\n" }));
        AssertNotInPool(() => Assert.Throws<TomlException>(() => TomlDocument.Parse(toml + "invalid")));
        AssertNotInPool(() => Assert.Throws<TomlException>(() => TomlDocument.Parse(toml + "a = '\uD800'")));

        void AssertNotInPool(Action action)
        {
            // The pool does not clear the arrays it creates, which can contain what is left of any object. Only the arrays that
            // were cleared before the action are checked.
            var clearedArrays = RentArrays();
            foreach (var array in clearedArrays)
            {
                array.AsSpan().Clear();
            }

            ReturnArrays(clearedArrays);
            action();

            var secret = Encoding.UTF8.GetBytes(password);
            var arrays = RentArrays();
            foreach (var array in arrays.Intersect(clearedArrays, ReferenceEqualityComparer.Instance).Cast<byte[]>())
            {
                Assert.Equal(-1, array.AsSpan().IndexOf(secret));
            }

            ReturnArrays(arrays);
        }

        static List<byte[]> RentArrays()
        {
            var arrays = new List<byte[]>();
            for (var length = 16; length <= 1 << 16; length *= 2)
            {
                for (var i = 0; i < 4; i++)
                {
                    arrays.Add(ArrayPool<byte>.Shared.Rent(length));
                }
            }

            return arrays;
        }

        static void ReturnArrays(List<byte[]> arrays)
        {
            foreach (var array in arrays)
            {
                ArrayPool<byte>.Shared.Return(array);
            }
        }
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
