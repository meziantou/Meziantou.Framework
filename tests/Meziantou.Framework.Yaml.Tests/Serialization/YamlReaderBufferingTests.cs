using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlReaderBufferingTests
{
    [Fact]
    public void BufferCurrentNodeToStringAndFindDiscriminator_ExtractsValue_AndAdvancesReader()
    {
        var yaml = "- $type: dog\n  Name: Rex\n- $type: cat\n  Name: Mittens\n";
        var options = new YamlSerializerOptions { PropertyNameCaseInsensitive = false };

        var reader = YamlReader.Create(yaml, options);
        Assert.True(reader.Read());
        Assert.Equal(YamlTokenType.StartSequence, reader.TokenType);

        Assert.True(reader.Read());
        Assert.Equal(YamlTokenType.StartMapping, reader.TokenType);

        var buffered = YamlReader.BufferCurrentNodeToStringAndFindDiscriminator(reader, "$type", out var discriminator);
        Assert.Equal("dog", discriminator);
        Assert.Contains("$type: dog", buffered);
        Assert.Contains("Name: Rex", buffered);

        // Reader should be positioned at the next sequence item (second mapping).
        Assert.Equal(YamlTokenType.StartMapping, reader.TokenType);
        var buffered2 = YamlReader.BufferCurrentNodeToStringAndFindDiscriminator(reader, "$type", out var discriminator2);
        Assert.Equal("cat", discriminator2);
        Assert.Contains("$type: cat", buffered2);
        Assert.Contains("Name: Mittens", buffered2);

        Assert.Equal(YamlTokenType.EndSequence, reader.TokenType);
    }

    [Fact]
    public void BufferCurrentNodeToStringAndFindDiscriminator_RespectsCaseInsensitiveOption()
    {
        var yaml = "- $TYPE: dog\n  Name: Rex\n";
        var options = new YamlSerializerOptions { PropertyNameCaseInsensitive = true };

        var reader = YamlReader.Create(yaml, options);
        Assert.True(reader.Read());
        Assert.Equal(YamlTokenType.StartSequence, reader.TokenType);
        Assert.True(reader.Read());
        Assert.Equal(YamlTokenType.StartMapping, reader.TokenType);

        _ = YamlReader.BufferCurrentNodeToStringAndFindDiscriminator(reader, "$type", out var discriminator);
        Assert.Equal("dog", discriminator);
    }

    [Theory]
    [InlineData(false, "&a !dog\nName: Rex\n$type: dog\nOwner:\n  $type: person\n", "dog", "&a !dog\nName: Rex\nOwner:\n  $type: person\n")]
    [InlineData(true, "&a !dog\nName: Rex\n$type: dog\nOwner:\n  $type: person\n", "dog", "&a\nName: Rex\nOwner:\n  $type: person\n")]
    [InlineData(true, "&a !dog\n$type: dog\n", "dog", "&a {}\n")]
    public void BufferCurrentNodeToStringAndRemoveDiscriminator_RemovesTheRootDiscriminator(bool removeTag, string yaml, string expectedDiscriminator, string expectedBuffered)
    {
        var options = new YamlSerializerOptions();
        var reader = YamlReader.Create(yaml, options);
        Assert.True(reader.Read());

        var buffered = YamlReader.BufferCurrentNodeToStringAndRemoveDiscriminator(reader, "$type", removeTag, out var discriminator);

        Assert.Equal(expectedDiscriminator, discriminator);
        Assert.Equal(YamlTokenType.None, reader.TokenType);
        Assert.Equal(ReadTokens(expectedBuffered, options), ReadTokens(buffered, options));
    }

    [Fact]
    public void BufferCurrentNodeToStringAndRemoveDiscriminator_KeepsEveryEntryWithoutADiscriminatorPropertyName()
    {
        var options = new YamlSerializerOptions();
        var reader = YamlReader.Create("$type: dog\nName: Rex\n", options);
        Assert.True(reader.Read());

        var buffered = YamlReader.BufferCurrentNodeToStringAndRemoveDiscriminator(reader, discriminatorPropertyName: null, removeTag: false, out var discriminator);

        Assert.Null(discriminator);
        Assert.Equal(ReadTokens("$type: dog\nName: Rex\n", options), ReadTokens(buffered, options));
    }

    [Theory]
    [InlineData("\"42\"\n")]
    [InlineData("'true'\n")]
    [InlineData("42\n")]
    [InlineData("---\n")]
    [InlineData("|\n  line1\n  line2\n")]
    [InlineData(">\n  folded\n  text\n")]
    [InlineData("|+\n  kept\n\n")]
    [InlineData("- \"1\"\n- '2'\n- 3\n-\n- |-\n  4\n- a, [b]\n")]
    [InlineData("plain: 1\ndouble: \"2\"\nsingle: 'it''s'\nempty:\nquotedEmpty: ''\nliteral: |\n  text\nfolded: >-\n  text\n")]
    [InlineData("<<: {a: 1}\n\"<<\": 2\n'<<': 3\n\"42\": plain key\n'x': single key\n")]
    [InlineData("tagged: !custom '42'\nanchored: &a \"x\"\nalias: *a\nemptyTagged: !custom\nemptyAnchored: &b\nlist: [a, 'b', \"c\"]\nmap: {k: 'v'}\n")]
    [InlineData("!!str 42\n")]
    [InlineData("value: !!int \"1\"\nempty: !!null\n")]
    [InlineData("!!map\nlist: !!seq\n- !!str 1\nmap: !!map {k: !!str v}\nflow: !!seq [a]\n")]
    [InlineData("!<tag:example.com,2024:x> value\n")]
    [InlineData("- !<tag:example.com,2024:a%21b%3E%20c> 1\n- !local%21tag x\n- !%E2%9C%93 y\n- ! 42\n- !<!verbatim-local> z\n- &a !!str b\n")]
    [InlineData("%TAG !e! tag:example.com,2024:app/\n---\n- !e!foo bar\n- !e!%5Bx%5D baz\n")]
    [InlineData("%TAG !e! tag.com,2024:app/\n---\n- !e!foo bar\n- !e!%5Bx%5D {!e!k key: !e!v }\n- !<tag:example.com,2024:x> [!e!foo]\n")]
    [InlineData("%TAG !a! ta?g:x/\n%TAG !b! %2Cx\n%TAG !c! %23\n%TAG !d! %F0%9F%98%80\n---\n!a!map\n!b!y &k key: !c!y v\n!d!y other: !d!%F0%9F%98%80 |\n  text\n")]
    [InlineData("%TAG !e! x\n---\n!e!%21y%2C%25 'scalar'\n")]
    [InlineData("&a {}\n")]
    [InlineData("!tag []\n")]
    [InlineData("&a !tag {}\n")]
    [InlineData("&k key: v\nother: *k\n!!str 23: !!bool false\n? !local &q 'quoted'\n: x\n")]
    public void BufferCurrentNodeToString_PreservesScalarStyles(string yaml)
    {
        foreach (var writeIndented in new[] { true, false })
        {
            var options = new YamlSerializerOptions { WriteIndented = writeIndented };
            var reader = YamlReader.Create(yaml, options);
            Assert.True(reader.Read());

            var buffered = YamlReader.BufferCurrentNodeToString(reader);

            Assert.Equal(YamlTokenType.None, reader.TokenType);
            Assert.Equal(ReadTokens(yaml, options), ReadTokens(buffered, options));
        }
    }

    [Fact]
    public void BufferCurrentNodeToString_DeclaresTheTagsThatAreNotUris()
    {
        var reader = YamlReader.Create("%TAG !e! tag.com,2024:app/\n---\n- !e!foo a\n- !e!bar b\n- c\n");
        Assert.True(reader.Read());

        var buffered = YamlReader.BufferCurrentNodeToString(reader);

        Assert.Equal("%TAG !t! tag.com,2024:app/\n---\n- !t!foo a\n- !t!bar b\n- c", buffered.ReplaceLineEndings("\n").TrimEnd());
    }

    // Sequences whose items are buffered one by one
    [Theory]
    [InlineData("- $type: dog\n  Name: Rex\n- $type: cat\n  Name: Mittens\n")]
    [InlineData("- Name: Rex\n  $type: dog\n  Tags: [a, b, {c: d}]\n  Notes: |\n    line 1\n    line 2\n  Folded: >\n    a\n    b\n")]
    [InlineData("- &a {$type: dog, Name: &n Rex}\n- {$type: cat, Friend: *a, Name: *n}\n- *a\n")]
    [InlineData("- &x [1, 2]\n- $type: dog\n  Values: *x\n  Other: &y {k: v}\n  Again: *y\n  Name: &z again\n- *x\n")]
    [InlineData("- &s one\n- {$type: dog, A: *s, B: &s two, C: *s}\n")]
    [InlineData("- $type: dog\n  Nothing: ~\n  Empty:\n  Text: 'single'\n  More: \"double\\n\"\n  Tagged: !!str 12\n  Number: 0x1F\n")]
    [InlineData("- !dog\n  Name: Rex\n  Multi: a\n    b\n\n    c\n- plain scalar\n- [1, [2, [3]]]\n- {}\n- []\n- !!str\n")]
    [InlineData("- !dog\n  $type: dog\n- &a !cat {$type: cat}\n")]
    [InlineData("%TAG !e! tag.com,2024:app/\n---\n- !e!dog {$type: dog, Name: !e!name Rex}\n- !e!cat {$type: cat}\n")]
    [InlineData("- {&a $type: dog, Name: Rex}\n- {!k $type: cat, Name: Tom}\n- {&b !k $type: cat}\n")]
    [InlineData("- $type: [not, a, scalar]\n")]
    [InlineData("- Nested:\n    $type: cat\n  $type: dog\n  $type: second\n")]
    public void BufferCurrentNodeAndRemoveDiscriminator_ReadsTheTokensOfTheNodeWrittenBackToText(string yaml)
    {
        foreach (var referenceHandling in new[] { YamlReferenceHandling.None, YamlReferenceHandling.Preserve })
        {
            foreach (var removeTag in new[] { false, true })
            {
                var options = new YamlSerializerOptions { ReferenceHandling = referenceHandling };
                var fromEvents = YamlReader.Create(yaml, options);
                var fromText = YamlReader.Create(yaml, options);
                Assert.True(fromEvents.Read() && fromEvents.Read());
                Assert.True(fromText.Read() && fromText.Read());

                while (fromText.TokenType != YamlTokenType.EndSequence)
                {
                    string expected;
                    try
                    {
                        var buffered = YamlReader.BufferCurrentNodeToStringAndRemoveDiscriminator(fromText, "$type", removeTag, out var expectedDiscriminator);
                        expected = expectedDiscriminator + "\n" + ReadTokens(fromText.CreateReader(buffered));
                    }
                    catch (YamlException exception)
                    {
                        // The same failure, where the node is in its document
                        var actualException = Assert.Throws<YamlException>(() => fromEvents.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag, out _));
                        Assert.Equal(exception.Message, actualException.Message);
                        break;
                    }

                    var reader = fromEvents.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag, out var discriminator);
                    Assert.Equal(expected, discriminator + "\n" + ReadTokens(reader));
                    Assert.Equal(fromText.TokenType, fromEvents.TokenType);
                }
            }
        }
    }

    // The node is read after all its anchors are known: an alias still refers to the node that is before it
    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_AliasRefersToTheNodeBeforeIt()
    {
        var options = new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve };
        var reader = YamlReader.Create("- &x [1, 2]\n- {$type: dog, Values: *x, Name: &x again, Other: *x}\n", options);
        Assert.True(reader.Read() && reader.Read());
        reader.Skip();

        var buffered = reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out var discriminator);

        Assert.Equal("dog", discriminator);
        Assert.Equal("StartMapping||||\nScalar|Values|||\nAlias||||x\nScalar|Name|||\nScalar|again||x|\nScalar|Other|||\nScalar|again|||\nEndMapping||||", ReadTokens(buffered));
    }

    [Theory]
    [InlineData("$type: dog\nName: Rex\n", false, "dog")]
    [InlineData("Name: Rex\n$type: dog\n", false, "dog")]
    [InlineData("Nested:\n  $type: cat\nItems:\n  - $type: fish\n$type: dog\n", false, "dog")]
    [InlineData("? {$type: cat}\n: {$type: fish}\n$type: dog\n", false, "dog")]
    [InlineData("$type: dog\n$type: cat\n", false, "dog")]
    [InlineData("$type:\nName: Rex\n", false, "")]
    [InlineData("Name: $type\n$type: dog\n", false, "dog")]
    [InlineData("Name: $type\nOther: dog\n", false, null)]
    [InlineData("$TYPE: dog\n", false, null)]
    [InlineData("$TYPE: dog\n", true, "dog")]
    [InlineData("[$type, dog]\n", false, null)]
    [InlineData("$type\n", false, null)]
    public void BufferCurrentNodeAndRemoveDiscriminator_FindsTheDiscriminatorOfTheRootMappingOnly(string yaml, bool caseInsensitive, string? expected)
    {
        var reader = YamlReader.Create(yaml, new YamlSerializerOptions { PropertyNameCaseInsensitive = caseInsensitive });
        Assert.True(reader.Read());

        reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out var discriminator);

        Assert.Equal(expected, discriminator);
        Assert.Equal(YamlTokenType.None, reader.TokenType);
    }

    // A mapping of a buffered node is read from the same events, with its own discriminators and its own tag removed
    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_ReadsAPartOfABufferedNode()
    {
        var reader = YamlReader.Create("- !a {$type: x, k: {n: 1}, child: !b {i: [1, 2], kind: y, $type: z, last: {m: 2}}, end: 3}\n- next\n", new YamlSerializerOptions());
        reader.Read();
        reader.Read();

        var first = reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out var type);
        Assert.Equal("x", type);
        Assert.Equal("next", reader.ScalarValue);

        first.Read();
        Assert.Equal("!a", first.Tag);
        var again = first.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: true, out type);
        Assert.Null(type);
        Assert.False(first.Read());

        again.Read();
        Assert.Null(again.Tag);
        again.Read();
        Assert.Equal("k", again.ScalarValue);
        again.Read();
        again.Skip();
        Assert.Equal("child", again.ScalarValue);
        again.Read();

        var child = again.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out type);
        Assert.Equal("z", type);
        Assert.Equal("end", again.ScalarValue);
        child.Read();
        child = child.BufferCurrentNodeAndRemoveDiscriminator("kind", removeTag: true, out type);
        Assert.Equal("y", type);

        var tokens = new List<string>();
        while (child.Read())
        {
            Assert.Null(child.Tag);
            tokens.Add(child.ScalarValue ?? child.TokenType.ToString());
        }

        Assert.Equal(["StartMapping", "i", "StartSequence", "1", "2", "EndSequence", "last", "StartMapping", "m", "2", "EndMapping", "EndMapping"], tokens);
    }

    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_RejectsADiscriminatorThatIsNotAScalarWhereItIs()
    {
        var reader = YamlReader.Create("Name: Rex\n$type:\n  - dog\n");
        Assert.True(reader.Read());

        var exception = Assert.Throws<YamlException>(() => reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out _));

        Assert.Equal(2, exception.Start.Line);
    }

    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_RejectsTheEndOfACollection()
    {
        var reader = YamlReader.Create("[]\n");
        Assert.True(reader.Read() && reader.Read());
        Assert.Equal(YamlTokenType.EndSequence, reader.TokenType);

        var exception = Assert.Throws<YamlException>(() => reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out _));

        Assert.Equal(YamlTokenType.EndSequence, reader.TokenType);
        Assert.Contains("Unexpected token 'EndSequence'", exception.Message);
    }

    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_ReportsThePositionsOfTheNodeInItsDocument()
    {
        var reader = YamlReader.Create("Animals:\n  - $type: dog\n    Name: Rex\n");
        Assert.True(reader.Read() && reader.Read() && reader.Read() && reader.Read());
        Assert.Equal(YamlTokenType.StartMapping, reader.TokenType);

        var buffered = reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out _);

        Assert.True(buffered.Read());
        Assert.Equal(YamlTokenType.StartMapping, buffered.TokenType);
        Assert.Equal(1, buffered.Start.Line);
        Assert.Equal(4, buffered.Start.Column);

        Assert.True(buffered.Read() && buffered.Read());
        Assert.Equal("Rex", buffered.ScalarValue);
        Assert.Equal(2, buffered.Start.Line);
        Assert.Equal(10, buffered.Start.Column);
    }

    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_NodesBufferedOneAfterTheOtherAreIndependent()
    {
        // The readers of two nodes are read after both were buffered, and the first one after the second
        var reader = YamlReader.Create("- {$type: dog, Name: Rex, Age: 3}\n- {$type: cat, Name: Tom, Age: 4}\n");
        Assert.True(reader.Read() && reader.Read());

        var first = reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out var firstDiscriminator);
        var second = reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out var secondDiscriminator);

        Assert.Equal("dog", firstDiscriminator);
        Assert.Equal("cat", secondDiscriminator);
        Assert.Equal("StartMapping||||\nScalar|Name|||\nScalar|Tom|||\nScalar|Age|||\nScalar|4|||\nEndMapping||||", ReadTokens(second));
        Assert.Equal("StartMapping||||\nScalar|Name|||\nScalar|Rex|||\nScalar|Age|||\nScalar|3|||\nEndMapping||||", ReadTokens(first));
    }

    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_KeepsTheKeysThatAreNotScalars()
    {
        var reader = YamlReader.Create("$type: dog\n? [complex, key]\n: value\n? {a: b}\n: other\n");
        Assert.True(reader.Read());

        var buffered = reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out var discriminator);

        Assert.Equal("dog", discriminator);
        Assert.Equal(
            "StartMapping||||\nStartSequence||||\nScalar|complex|||\nScalar|key|||\nEndSequence||||\nScalar|value|||\nStartMapping||||\nScalar|a|||\nScalar|b|||\nEndMapping||||\nScalar|other|||\nEndMapping||||",
            ReadTokens(buffered));
    }

    [Fact]
    public void BufferCurrentNodeAndRemoveDiscriminator_CountsTheItemsOfAnAnchoredSequenceOfTheNode()
    {
        var reader = YamlReader.Create("$type: dog\nValues: &v [1, [2, 3], {a: b}]\n", new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve });
        Assert.True(reader.Read());
        var buffered = reader.BufferCurrentNodeAndRemoveDiscriminator("$type", removeTag: false, out _);
        Assert.True(buffered.Read() && buffered.Read() && buffered.Read());
        Assert.Equal(YamlTokenType.StartSequence, buffered.TokenType);

        var array = buffered.CreateAnchoredArray<object>();

        Assert.NotNull(array);
        Assert.HasCount(3, array);
    }

    private static string ReadTokens(YamlReader reader)
    {
        var tokens = new List<string>();
        while (reader.Read())
        {
            tokens.Add($"{reader.TokenType}|{reader.ScalarValue}|{reader.Tag}|{reader.Anchor}|{reader.Alias}");
        }

        return string.Join("\n", tokens);
    }

    private static List<(YamlTokenType TokenType, string? Value, ScalarStyle Style, string? Tag, string? Anchor, string? Alias)> ReadTokens(string yaml, YamlSerializerOptions options)
    {
        var tokens = new List<(YamlTokenType, string?, ScalarStyle, string?, string?, string?)>();
        var reader = YamlReader.Create(yaml, options);
        while (reader.Read())
        {
            tokens.Add((reader.TokenType, reader.ScalarValue, reader.ScalarStyle, reader.Tag, reader.Anchor, reader.Alias));
        }

        return tokens;
    }
}
