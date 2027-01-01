using System.Runtime.InteropServices;
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Yaml.Events;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;
using Meziantou.Framework.Yaml.Syntax;
using TagDirective = Meziantou.Framework.Yaml.Tokens.TagDirective;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>
/// Malformed YAML must only throw <see cref="YamlException"/>. The two look-ahead buffers of the parser must produce the
/// same events, the syntax tree must accept exactly what the parser accepts, a loaded stream must save to YAML that
/// loads back to the same text, the emitter must write events that parse back to the same nodes, and the overloads of
/// the serializer must agree and round-trip the values they read.
/// </summary>
public static class YamlFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "---", "...", "%YAML 1.2", "%YAML 1.1", "%TAG ! tag:example.com,2000:", "%TAG !e! tag:e,2000:", "!", "!!", "!!str", "!!int", "!!float", "!!bool", "!!null", "!!map", "!!seq", "!!set", "!!omap", "!!binary",
        "!<tag:yaml.org,2002:str>", "!e!local", "&a ", "*a", "<<", "? ", ": ", "- ", "-", ":", "?", "|", ">", "|-", "|+", ">-", ">+", "|2", ">1-", "{", "}", "[", "]", ", ", "#", " #", "'", "''", "\"", "\\", "\\u263A", "\\x0d", "\\N", "\\_", "\\L", "\\P", "\\\n",
        "\t", "\n", "\r\n", "\r", "\u0085", "\u2028", "\uFEFF", "  ", "null", "~", "true", "false", "yes", ".inf", "-.inf", ".nan", "0x1F", "0o17", "1e3", "2001-12-14t21:59:43.10-05:00",
    ];

    private static readonly UnicodeEncoding Utf16Strict = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding Utf16BigEndianStrict = new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly UTF32Encoding Utf32Strict = new(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);

    private static readonly TagDirective[] DefaultTagDirectives = [new("!", "!"), new("!!", "tag:yaml.org,2002:")];

    private static readonly YamlSerializerOptions LoadOptions =new() { MaxDepth = 64, MaxAliasExpansionNodeCount = 10_000 };

    private static readonly Yaml.Schemas.SchemaBase[] ResolutionSchemas = [new Yaml.Schemas.JsonSchema(), new Yaml.Schemas.CoreSchema(), new Yaml.Schemas.ExtendedSchema()];

    private static readonly string[] ScalarResolutionTokens =
    [
        "0x", "0o", "0b", ".inf", ".Inf", ".INF", ".nan", ".NaN", ".NAN", "e+", "E-", "_", "~", "null", "true", "false", "yes", "off",
        "2001-12-14", "t21:59:43.10-05:00", "T21:59:43Z", " Z", ":", "-", "+", ".",
    ];

    private static readonly Type[] TypedResolutionTypes = [typeof(int), typeof(long), typeof(ulong), typeof(double), typeof(bool), typeof(DateTime)];

    private static readonly string[] NumericsTokens =
    [
        "Real", "Imaginary", "real", "imaginary", "Magnitude", "Phase", "Complex", "Optional", "Values", "Ratio", "Wide", "Unsigned", "Big", "WideKeys", "TextRatio", "TextWide", "TextBig", "Infinity", "NaN", "0x", "0o", "0b", "BFloat16",
        "Decimal32", "Decimal64", "Decimal128", "ComplexDouble", "ComplexHalf", "ComplexDecimal", ".nan", ".inf", "-.inf",
        "1.50", "1E+400", "1e-400", "1_000.5", "9.999999E+96", "0.1000000000000000000000000000000001", "{Real: 1.5, Imaginary: -2.0}",
    ];

    private static readonly YamlSerializerOptions[] IntegerOptions =
    [
        new() { MaxDepth = 64 },
        new() { MaxDepth = 64, UseSchema = true },
        new() { MaxDepth = 64, UseSchema = true, Schema = YamlSchemaKind.Json },
        new() { MaxDepth = 64, UseSchema = true, Schema = YamlSchemaKind.Extended },
    ];

    private static readonly YamlSerializerOptions[] NumericsOptions =
    [
        new() { MaxDepth = 64 },
        new() { MaxDepth = 64, PropertyNamingPolicy = YamlNamingPolicy.CamelCase },
        new() { MaxDepth = 64, PropertyNameCaseInsensitive = true },
    ];

    private static readonly string[] BufferedNodeTokens = ["$type", "$TYPE", "$type: "];

    /// <summary>
    /// The reader of the events of a buffered node, which polymorphic values are read from, reads the tokens that the reader
    /// of the node written back to text reads, finds the same discriminator and reports the same errors. Its positions
    /// are positions of the input. The node written back to text cannot have a key that is not a scalar: the events keep
    /// it. Its aliases are resolved once all its anchors are read, so it reads an alias as a scalar that is after it and
    /// that has the same anchor: the events keep the alias.
    /// </summary>
    [FuzzTarget("yaml-buffered-node")]
    [FuzzSeedSource(nameof(GetBufferedNodeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(BufferedNodeTokens))]
    internal static void BufferedNode(byte flags, string yaml)
    {
        var options = new YamlSerializerOptions
        {
            MaxDepth = 64,
            ReferenceHandling = (flags & 1) != 0 ? YamlReferenceHandling.Preserve : YamlReferenceHandling.None,
            PropertyNameCaseInsensitive = (flags & 2) != 0,
        };
        var removeTag = (flags & 4) != 0;
        var discriminatorPropertyName = (flags & 8) != 0 ? null : "$type";

        var fromText = YamlReader.Create(yaml, options);
        var fromEvents = YamlReader.Create(yaml, options);
        try
        {
            if (!fromText.Read())
                return;
        }
        catch (YamlException)
        {
            return;
        }

        fromEvents.Read();

        // The items of a root sequence are buffered one by one, after the anchors of the items before them
        var readsItems = fromText.TokenType is YamlTokenType.StartSequence;
        if (readsItems)
        {
            try
            {
                if (!fromText.Read())
                    return;
            }
            catch (YamlException)
            {
                return;
            }

            fromEvents.Read();
        }

        do
        {
            string? expectedDiscriminator;
            List<BufferedToken> expected;
            try
            {
                var buffered = YamlReader.BufferCurrentNodeToStringAndRemoveDiscriminator(fromText, discriminatorPropertyName, removeTag, out expectedDiscriminator);
                expected = ReadBufferedTokens(fromText.CreateReader(buffered), yaml.Length, checkPositions: false);
            }
            catch (YamlException exception)
            {
                string? actualMessage = null;
                try
                {
                    fromEvents.BufferCurrentNodeAndRemoveDiscriminator(discriminatorPropertyName, removeTag, out _);
                }
                catch (YamlException actualException)
                {
                    actualMessage = actualException.Message;
                }

                if (actualMessage != exception.Message)
                {
                    FuzzAssert.True(exception.Message.Contains(NonScalarKeyMessage, StringComparison.Ordinal), $"The buffered node reports another error: {actualMessage ?? "no error"} instead of {exception.Message}");
                }

                return;
            }

            var reader = fromEvents.BufferCurrentNodeAndRemoveDiscriminator(discriminatorPropertyName, removeTag, out var discriminator);
            var actual = ReadBufferedTokens(reader, yaml.Length, checkPositions: true);
            for (var i = 0; i < Math.Min(expected.Count, actual.Count); i++)
            {
                if (actual[i].Alias is { } alias && expected[i].Type is YamlTokenType.Scalar && yaml.IndexOf("&" + alias, actual[i].Index, StringComparison.Ordinal) >= 0)
                {
                    expected[i] = actual[i];
                }
            }

            FuzzAssert.Equal(expectedDiscriminator, discriminator, "The events of the node and the node written back to text have different discriminators");
            FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', actual), "The events of the node and the node written back to text read different tokens");
            FuzzAssert.Equal(fromText.TokenType, fromEvents.TokenType, "The readers are not after the node");
        }
        while (readsItems && fromText.TokenType is not (YamlTokenType.EndSequence or YamlTokenType.None));

        static List<BufferedToken> ReadBufferedTokens(YamlReader reader, int length, bool checkPositions)
        {
            var tokens = new List<BufferedToken>();
            while (reader.Read())
            {
                tokens.Add(new BufferedToken(reader.TokenType, reader.ScalarValue, reader.Tag, reader.Anchor, reader.Alias) { Index = checkPositions ? reader.Start.Index : 0 });
                if (checkPositions)
                {
                    FuzzAssert.True(reader.Start.Index >= 0 && reader.Start.Index <= reader.End.Index && reader.End.Index <= length, $"The token {reader.TokenType} is at {reader.Start.Index}..{reader.End.Index}, outside of the input");
                }
            }

            return tokens;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BufferedToken(YamlTokenType Type, string? Value, string? Tag, string? Anchor, string? Alias)
    {
        /// <summary>Gets the position of the token in the input, which is not compared.</summary>
        public int Index { get; init; }

        public bool Equals(BufferedToken other)
            => Type == other.Type && Value == other.Value && Tag == other.Tag && Anchor == other.Anchor && Alias == other.Alias;

        public override int GetHashCode() => HashCode.Combine(Type, Value, Tag, Anchor, Alias);

        public override string ToString() => $"{Type}|{Value}|{Tag}|{Anchor}|{Alias}";
    }

    // The error of the node written back to text when it has a key that is not a scalar, such as "? [a]: b" or "*a : b"
    private const string NonScalarKeyMessage = "Expected a scalar key token but found '";

    private static IEnumerable<(string Name, byte[] Data)> GetBufferedNodeSeeds()
    {
        var index = 0;
        foreach (var (id, yaml) in GetSuiteCases())
        {
            yield return FuzzSeed.FromText(id, [(byte)(index % 16)], yaml);
            index++;
        }

        foreach (var (id, yaml) in BufferedNodeCases)
        {
            for (var flags = 0; flags < 16; flags++)
            {
                yield return FuzzSeed.FromText(id + "-" + flags.ToString(CultureInfo.InvariantCulture), [(byte)flags], yaml);
            }
        }
    }

    // The polymorphic values of the tests of the buffered node reader
    private static readonly (string Id, string Yaml)[] BufferedNodeCases =
    [
        ("discriminators", "- $type: dog\n  Name: Rex\n- $type: cat\n  Name: Mittens\n"),
        ("discriminator-last", "- Name: Rex\n  $type: dog\n  Tags: [a, b, {c: d}]\n  Notes: |\n    line 1\n    line 2\n  Folded: >\n    a\n    b\n"),
        ("anchors-between-items", "- &a {$type: dog, Name: &n Rex}\n- {$type: cat, Friend: *a, Name: *n}\n- *a\n"),
        ("anchor-redefined-in-item", "- &x [1, 2]\n- $type: dog\n  Values: *x\n  Other: &y {k: v}\n  Again: *y\n  Name: &x again\n- *x\n"),
        ("alias-before-redefinition", "- &s one\n- {$type: dog, A: *s, B: &s two, C: *s}\n"),
        ("scalar-styles", "- $type: dog\n  Nothing: ~\n  Empty:\n  Text: 'single'\n  More: \"double\\n\"\n  Tagged: !!str 12\n  Number: 0x1F\n"),
        ("tags", "- !dog\n  $type: dog\n- &a !cat {$type: cat}\n- !!str\n- [1, [2, [3]]]\n"),
        ("discriminator-not-a-scalar", "- Name: Rex\n  $type: [not, a, scalar]\n"),
        ("nested-and-duplicate-discriminators", "Nested:\n  $type: cat\n$TYPE: dog\n$type: second\n? {$type: key}\n: value\n"),
        ("tags-that-are-not-uris", "%TAG !e! tag.com,2000:app/\n%TAG !f! x\n---\n- !e!dog {$type: dog, !e!k Name: !f!name Rex}\n- !e!foo bar\n- !f!seq [!f!%21%2C a]\n"),
        ("discriminator-key-with-properties", "- {&a $type: dog, Name: Rex}\n- {!k $type: cat, Name: Tom}\n- {&b !k $type: cat}\n"),
        ("merge-keys", "- &d {Age: 5}\n- {$type: cat, <<: *d, Lives: 9}\n- $type: dog\n  <<: &e {Friends: [{$type: cat}]}\n"),
        ("merge-alias-before-redefinition", "- $type: dog\n  Friends:\n    - &d {$type: cat, Age: 1}\n    - {$type: dog, <<: *d}\n    - &d {$type: cat, Age: 2}\n    - {$type: dog, <<: *d}\n- {$type: dog, <<: *d}\n"),
    ];

    /// <summary>
    /// The tokens, indicators and properties of <see cref="Utf8YamlReader"/> cover every byte that is not
    /// whitespace, a line break or a comment. Reading the input in parts gives the same tokens at the same positions,
    /// and <see cref="YamlDocument"/> holds the same nodes. A clone of a node holds the same nodes at the same positions.
    /// The fast paths of the common nodes read the same tokens, and report the same errors, as the general path.
    /// </summary>
    [FuzzTarget("yaml-utf8-reader")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Utf8Reader(ReadOnlySpan<byte> data)
    {
        var yaml = FuzzText.Decode(data);
        var utf8 = Encoding.UTF8.GetBytes(yaml);
        var partSize = 1 + (data.Length % 13);
        foreach (var chunkSize in (int[])[0, partSize])
        {
            FuzzAssert.Equal(ReadUtf8ReaderTokens(utf8, chunkSize, generalPathOnly: true), ReadUtf8ReaderTokens(utf8, chunkSize, generalPathOnly: false), $"The fast paths and the general path read different tokens (parts of {chunkSize} bytes)");
        }

        var actual = ReadUtf8ReaderNodes(utf8);
        if (actual.Error is null)
        {
            var coverageError = CheckUtf8ReaderTokenCoverage(utf8);
            FuzzAssert.True(coverageError is null, $"The tokens of the reader do not cover the input: {coverageError}");

            var positions = ReadUtf8ReaderPositions(utf8, chunkSize: 0);
            var chunkSize = 1 + (data.Length % 13);
            FuzzAssert.Equal(positions, ReadUtf8ReaderPositions(utf8, chunkSize), $"Reading the input in parts of {chunkSize} bytes gives different tokens");

            using var document = YamlDocument.Parse(utf8);
            var documentNodes = new List<string>();
            for (var i = 0; i < document.DocumentCount; i++)
            {
                AddReadOnlyNodes(document.GetDocumentRoot(i), documentNodes);
            }

            var readerNodes = actual.Events.Split('\n').Where(line => line.Length > 0 && !line.StartsWith("+DOC", StringComparison.Ordinal) && !line.StartsWith("-DOC", StringComparison.Ordinal));
            FuzzAssert.Equal(string.Join('\n', readerNodes), string.Join('\n', documentNodes), "The read-only document and the reader read different nodes");
            CheckClones(document, data.Length);
            CheckPositions(document, utf8);
            CheckAliases(document);
            CheckScalarValues(document);
            CheckInputLimits(utf8, documentNodes.Count(line => line[0] != '-'));
        }
    }

    /// <summary>
    /// The bytes of the input are read as they are, so they can be invalid UTF-8. The validation of whole runs of text reads
    /// the same tokens, and reports the same errors at the same positions, as the validation of the characters one by one.
    /// An input that is read is valid UTF-8.
    /// </summary>
    [FuzzTarget("yaml-utf8-reader-bytes")]
    [FuzzSeedSource(nameof(GetUtf8ReaderBytesSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(InvalidSequences))]
    [FuzzDictionary(nameof(NonAsciiTextTokens))]
    internal static void Utf8ReaderBytes(ReadOnlySpan<byte> data)
    {
        var utf8 = data.ToArray();
        foreach (var chunkSize in (int[])[0, 1 + (data.Length % 13)])
        {
            var tokens = ReadUtf8ReaderTokens(utf8, chunkSize, generalPathOnly: false);
            FuzzAssert.Equal(ReadUtf8ReaderTokens(utf8, chunkSize, generalPathOnly: true), tokens, $"The fast paths and the general path read different tokens (parts of {chunkSize} bytes)");
            FuzzAssert.True(tokens.Contains("error: ", StringComparison.Ordinal) || System.Text.Unicode.Utf8.IsValid(utf8), "An input that is not valid UTF-8 is read");
        }
    }

    // Invalid UTF-8, and the characters that are not printable
    private static readonly byte[][] InvalidSequences =
    [
        [0x80], [0xC0, 0x80], [0xC3], [0xE2, 0x82], [0xED, 0xA0, 0x80], [0xF0, 0x9F, 0x98], [0xF4, 0x90, 0x80, 0x80], [0xFF], [0x01], [0x7F],
        [0xC2, 0x80], [0xC2, 0x85], [0xC2, 0x9F], [0xEF, 0xBB, 0xBF], [0xEF, 0xBF, 0xBE], [0xEF, 0xBF, 0xBF],
    ];

    private static readonly string[] NonAsciiTextTokens = ["\u65E5\u672C\u8A9E\u65E5\u672C\u8A9E", "\u00E9\u00E8\u00E0\u00E7\u00F9"];

    private static IEnumerable<(string Name, byte[] Data)> GetUtf8ReaderBytesSeeds()
    {
        foreach (var seed in GetSeeds())
        {
            yield return seed;
        }

        var text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("\u65E5\u00E9 a", 8)));
        foreach (var (id, prefix, suffix) in ((string, string, string)[])[("double-quoted", "a: \"", "\"\n"), ("single-quoted", "a: '", "'\n"), ("plain", "a: ", "\n"), ("flow", "[", "]\n"), ("block", "|\n  ", "\n"), ("comment", "# ", "\na\n"), ("anchor", "&", " a\n")])
        {
            for (var i = 0; i < InvalidSequences.Length; i++)
            {
                yield return (id + "-" + i.ToString(CultureInfo.InvariantCulture), [.. Encoding.UTF8.GetBytes(prefix), .. text, .. InvalidSequences[i], .. text, .. Encoding.UTF8.GetBytes(suffix)]);
            }
        }
    }

    // The limits accept an input that reaches them, and reject one that exceeds them by one, whole or read by a few bytes
    private static void CheckInputLimits(byte[] utf8, int nodeCount)
    {
        var hasByteOrderMark = utf8.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        foreach (var createStream in (Func<Stream>[])[() => new MemoryStream(utf8), () => new TrickleStream(utf8)])
        {
            FuzzAssert.True(IsAccepted(createStream(), new Utf8YamlReaderOptions { MaxInputLength = utf8.Length, MaxNodeCount = nodeCount }), "An input that reaches the limits is rejected");
            FuzzAssert.True(IsReadAsEvents(createStream(), new Utf8YamlReaderOptions { MaxInputLength = utf8.Length, MaxNodeCount = nodeCount }), "The events of an input that reaches the limits are rejected");

            // 0 means no limit
            if (nodeCount > 1)
            {
                FuzzAssert.True(!IsAccepted(createStream(), new Utf8YamlReaderOptions { MaxNodeCount = nodeCount - 1 }), "An input with too many nodes is accepted");
                FuzzAssert.True(!IsReadAsEvents(createStream(), new Utf8YamlReaderOptions { MaxNodeCount = nodeCount - 1 }), "The events of an input with too many nodes are accepted");
            }

            if (utf8.Length > 1 && !hasByteOrderMark)
            {
                FuzzAssert.True(!IsAccepted(createStream(), new Utf8YamlReaderOptions { MaxInputLength = utf8.Length - 1 }), "An input that is too long is accepted");
                FuzzAssert.True(!IsReadAsEvents(createStream(), new Utf8YamlReaderOptions { MaxInputLength = utf8.Length - 1 }), "The events of an input that is too long are accepted");
            }
        }

        static bool IsAccepted(Stream stream, Utf8YamlReaderOptions options)
        {
            try
            {
                YamlDocument.Parse(stream, options).Dispose();
                return true;
            }
            catch (YamlException)
            {
                return false;
            }
        }

        static bool IsReadAsEvents(Stream stream, Utf8YamlReaderOptions options)
        {
            try
            {
                var source = new Utf8YamlTokenSource(stream, options, sourceName: null);
                while (source.Read())
                {
                }

                return true;
            }
            catch (YamlException)
            {
                return false;
            }
        }
    }

    private static readonly Regex CoreIntRegex = new(@"\A(?:[-+]?[0-9]+|0o[0-7]+|0x[0-9a-fA-F]+)\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
    private static readonly Regex CoreFloatRegex = new(@"\A(?:[-+]?(?:\.[0-9]+|[0-9]+(?:\.[0-9]*)?)(?:[eE][-+]?[0-9]+)?|[-+]?(?:\.inf|\.Inf|\.INF)|\.nan|\.NaN|\.NAN)\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));

    // The typed values of a scalar are the ones of the regular expressions of the core schema (YAML 1.2.2 §10.3.2), for a
    // plain scalar whose tag allows them
    private static void CheckScalarValues(YamlDocument document)
    {
        for (var i = 0; i < document.DocumentCount; i++)
        {
            Check(document.GetDocumentRoot(i));
        }

        static void Check(YamlElement node)
        {
            switch (node.Kind)
            {
                case YamlElementKind.Sequence:
                    foreach (var item in node.EnumerateSequence())
                    {
                        Check(item);
                    }

                    break;

                case YamlElementKind.Mapping:
                    foreach (var entry in node.EnumerateMapping())
                    {
                        Check(entry.Key);
                        Check(entry.Value);
                    }

                    break;

                case YamlElementKind.Scalar:
                    CheckScalar(node);
                    break;
            }
        }

        static void CheckScalar(YamlElement node)
        {
            var text = node.GetString();
            var isPlain = node.ScalarStyle is ScalarStyle.Plain;
            var isInt = isPlain && CoreIntRegex.IsMatch(text);
            var integer = System.Numerics.BigInteger.Zero;
            if (isInt)
            {
                integer = text switch
                {
                    ['0', 'x', .. var digits] => System.Numerics.BigInteger.Parse("0" + digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture),
                    ['0', 'o', .. var digits] => digits.Aggregate(System.Numerics.BigInteger.Zero, (value, digit) => (value * 8) + (digit - '0')),
                    _ => System.Numerics.BigInteger.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture),
                };
            }

            var hasInt64 = isInt && node.Tag is (null or "tag:yaml.org,2002:int") && integer >= long.MinValue && integer <= long.MaxValue;
            FuzzAssert.Equal(hasInt64, node.TryGetInt64(out var int64), $"TryGetInt64 of {FuzzAssert.Format(text)} with the tag {node.Tag}");
            FuzzAssert.Equal(hasInt64 ? (long)integer : 0, int64, $"The integer of {FuzzAssert.Format(text)}");

            var hasDouble = isPlain && node.Tag switch
            {
                null or "tag:yaml.org,2002:float" => isInt || CoreFloatRegex.IsMatch(text),
                "tag:yaml.org,2002:int" => isInt,
                _ => false,
            };
            FuzzAssert.Equal(hasDouble, node.TryGetDouble(out var number), $"TryGetDouble of {FuzzAssert.Format(text)} with the tag {node.Tag}");
            if (hasDouble && isInt)
            {
                FuzzAssert.Equal(double.Parse(integer.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), number, $"The number of {FuzzAssert.Format(text)}");
            }

            var hasBoolean = isPlain && node.Tag is (null or "tag:yaml.org,2002:bool") && text is ("true" or "True" or "TRUE" or "false" or "False" or "FALSE");
            FuzzAssert.Equal(hasBoolean, node.TryGetBoolean(out var boolean), $"TryGetBoolean of {FuzzAssert.Format(text)} with the tag {node.Tag}");
            FuzzAssert.Equal(hasBoolean && text[0] is ('t' or 'T'), boolean, $"The boolean of {FuzzAssert.Format(text)}");
        }
    }

    /// <summary>
    /// The writer writes YAML that reads back as the same nodes: the read-only document of the input, written with its
    /// styles, anchors and tags, gives the same values with the same types. Every scalar written as a string with the default style reads back as that string.
    /// </summary>
    [FuzzTarget("yaml-utf8-writer")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Utf8Writer(string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        YamlDocument source;
        try
        {
            source = YamlDocument.Parse(utf8);
        }
        catch (YamlException)
        {
            return;
        }

        using (source)
        {
            var output = WriteYaml(source.WriteTo);
            using (var written = ParseWriterOutput(output))
            {
                FuzzAssert.Equal(ReadTypedNodes(source), ReadTypedNodes(written), "The written YAML reads as other nodes");
            }

            // Every scalar as a string, with the style the writer chooses, and comments wherever they can be written
            var strings = WriteYaml(writer =>
            {
                var position = 0;
                for (var i = 0; i < source.DocumentCount; i++)
                {
                    if (i > 0)
                    {
                        writer.WriteStartDocument();
                    }

                    writer.WriteComment(CommentText);
                    WriteAsStrings(source.GetDocumentRoot(i), writer, inFlow: false, ref position);
                    writer.WriteComment(CommentText);
                }
            });

            using var stringDocument = ParseWriterOutput(strings);
            FuzzAssert.Equal(source.DocumentCount, stringDocument.DocumentCount, "The written YAML has another number of documents");
            for (var i = 0; i < source.DocumentCount; i++)
            {
                AssertSameStrings(source.GetDocumentRoot(i), stringDocument.GetDocumentRoot(i));
            }
        }

        // The scalars that the writer writes in one copy are the bytes of its general path
        static byte[] WriteYaml(Action<Utf8YamlWriter> write)
        {
            var output = Write(write, writesEveryScalarInFull: false);
            FuzzAssert.Equal(Encoding.UTF8.GetString(Write(write, writesEveryScalarInFull: true)), Encoding.UTF8.GetString(output), "The scalars written in one copy are not the bytes of the general path");
            return output;
        }

        static byte[] Write(Action<Utf8YamlWriter> write, bool writesEveryScalarInFull)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8YamlWriter(buffer) { WritesEveryScalarInFull = writesEveryScalarInFull })
            {
                write(writer);
            }

            return buffer.WrittenSpan.ToArray();
        }

        static YamlDocument ParseWriterOutput(byte[] output)
        {
            try
            {
                // The writer does not limit the length of the tags
                return YamlDocument.Parse(output, new Utf8YamlReaderOptions { MaxTagLength = int.MaxValue });
            }
            catch (YamlException ex)
            {
                throw new FuzzAssertionException($"The written YAML is invalid: {ex.Message}\n{Encoding.UTF8.GetString(output)}", ex);
            }
        }
    }

    private static readonly string[] WriterTextTokens = ["!", "!!", "!<", ">", "%20", "%C3%A9", "tag:a", "\n", " ", ",", "[", "]", "{", "}", "&", "*", "#", ": ", "\U0001F680", "\uFEFF", "\u0085", "\u2028"];

    /// <summary>
    /// <see cref="YamlWriter"/> rejects the names and the tags that are not valid, whatever a converter gives it: the text
    /// that it accepts is only read as the property that was written. The block styles keep the text of a string.
    /// </summary>
    [FuzzTarget("yaml-writer-properties")]
    [FuzzSeedSource(nameof(GetWriterPropertiesSeeds))]
    [FuzzDictionary(nameof(WriterTextTokens))]
    internal static void WriterProperties(string text)
    {
        // The text of a lone surrogate is not UTF-8
        var isValidText = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)) == text;

        if (Write(writer => writer.WriteAnchor(text), text) is { } anchored)
        {
            FuzzAssert.Equal(text, anchored.Anchor, "The anchor is read as another one");
            FuzzAssert.Equal(null, anchored.Tag, "The anchor is read as a tag");
        }

        if (Write(writer => writer.WriteTag(text), alias: null) is { } tagged)
        {
            FuzzAssert.Equal(null, tagged.Anchor, "The tag is read as an anchor");
            FuzzAssert.True(tagged.Tag is not null, "The tag is not read");
        }

        if (!isValidText)
            return;

        foreach (var style in (ScalarStyle[])[ScalarStyle.Literal, ScalarStyle.Folded])
        {
            var options = new YamlSerializerOptions { ScalarStylePreferences = new() { StringStyle = style } };
            var yaml = YamlSerializer.Serialize(text, options);
            FuzzAssert.Equal(text, YamlSerializer.Deserialize<string>(yaml, options), $"The string is read as another one from {FuzzAssert.Format(yaml)}");

            // A character outside of the Basic Multilingual Plane does not change the style
            var simpleText = string.Concat(text.EnumerateRunes().Select(rune => rune.IsBmp ? rune.ToString() : "\u4E00"));
            FuzzAssert.Equal(YamlSerializer.Serialize(simpleText, options)[0] is '|' or '>', yaml[0] is '|' or '>', "A character outside of the Basic Multilingual Plane changes the style");
        }

        static YamlElement? Write(Action<YamlWriter> writeProperty, string? alias)
        {
            var converter = new PropertyConverter(writeProperty, alias);
            string yaml;
            try
            {
                yaml = YamlSerializer.Serialize(new PropertyHolder(), new YamlSerializerOptions { Converters = [converter] });
            }
            catch (ArgumentException)
            {
                return null;
            }

            YamlDocument document;
            try
            {
                // The writer does not limit the length of the tags
                document = YamlDocument.Parse(yaml, new Utf8YamlReaderOptions { MaxTagLength = int.MaxValue });
            }
            catch (YamlException ex) when (alias is null && ex.Message.Contains("is not declared by a %TAG directive", StringComparison.Ordinal))
            {
                return null;
            }
            catch (YamlException ex)
            {
                throw new FuzzAssertionException($"The property gives YAML that cannot be read: {FuzzAssert.Format(yaml)}", ex);
            }

            var root = document.Root;
            FuzzAssert.Equal(YamlElementKind.Sequence, root.Kind, "The property adds content to the document");
            FuzzAssert.Equal(alias is null ? 2 : 3, root.GetLength(), "The property adds content to the document");
            FuzzAssert.Equal("value", root[0].GetString(), "The property changes the value");
            FuzzAssert.Equal("end", root[1].GetString(), "The property changes the next value");
            if (alias is not null)
            {
                FuzzAssert.Equal("value", root[2].ResolveAlias().GetString(), "The alias refers to another node");
            }

            return root[0];
        }
    }

    private sealed class PropertyHolder;

    private sealed class PropertyConverter(Action<YamlWriter> writeProperty, string? alias) : YamlConverter<PropertyHolder>
    {
        public override PropertyHolder? Read(YamlReader reader) => throw new NotSupportedException();

        public override void Write(YamlWriter writer, PropertyHolder value)
        {
            writer.WriteStartSequence();
            writeProperty(writer);
            writer.WriteScalar("value");
            writer.WriteScalar("end");
            if (alias is not null)
            {
                writer.WriteAlias(alias);
            }

            writer.WriteEndSequence();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWriterPropertiesSeeds()
    {
        string[] texts =
        [
            "a", "x\nadmin: true\nz", "x\n", "x y", "a:b", "\u65E5\u672C\U0001F680", "a]", "!t\nadmin: true", "!dog", "!a%20b", "!!str", "!<tag:example.com,2000:a[1]>", "!<!local>", "!a!b", "!", "!!", "!%4", "!%FF",
            "a \U0001F680\nb\n", "a\nb", "a\n\n b\n\n", "\U0001F680",
        ];

        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText("text-" + i.ToString(CultureInfo.InvariantCulture), texts[i]);
        }
    }

    // Indicators, a document marker and a line break: a comment must not change what is around it
    private const string CommentText = "a: [b] {c} 'd' \"e\" #f &g *h !i\n--- ...";

    private static void WriteAsStrings(YamlElement node, Utf8YamlWriter writer, bool inFlow, ref int position)
    {
        if (node.Kind is not YamlElementKind.Alias && node.Anchor is { } anchor)
        {
            writer.WriteAnchor(anchor);
        }

        switch (node.Kind)
        {
            case YamlElementKind.Alias:
                writer.WriteAliasValue(node.Anchor);
                break;

            case YamlElementKind.Scalar:
                writer.WriteStringValue(node.GetString());
                break;

            case YamlElementKind.Sequence:
                var flowSequence = inFlow || node.IsFlow;
                writer.WriteStartSequence(node.IsFlow ? YamlStyle.Flow : YamlStyle.Block);
                foreach (var item in node.EnumerateSequence())
                {
                    WriteCommentAt(writer, flowSequence, ref position);
                    WriteAsStrings(item, writer, flowSequence, ref position);
                }

                WriteCommentAt(writer, flowSequence, ref position);
                writer.WriteEndSequence();
                break;

            default:
                var flowMapping = inFlow || node.IsFlow;
                writer.WriteStartMapping(node.IsFlow ? YamlStyle.Flow : YamlStyle.Block);
                foreach (var entry in node.EnumerateMapping())
                {
                    WriteCommentAt(writer, flowMapping, ref position);
                    WriteAsStrings(entry.Key, writer, flowMapping, ref position);
                    WriteAsStrings(entry.Value, writer, flowMapping, ref position);
                }

                WriteCommentAt(writer, flowMapping, ref position);
                writer.WriteEndMapping();
                break;
        }
    }

    // A comment before every other entry of the block collections, and at the end of some of them
    private static void WriteCommentAt(Utf8YamlWriter writer, bool inFlow, ref int position)
    {
        if (!inFlow && position++ % 2 == 0)
        {
            writer.WriteComment(CommentText);
        }
    }

    private static void AssertSameStrings(YamlElement expected, YamlElement actual)
    {
        FuzzAssert.Equal(expected.Kind, actual.Kind, "A node written as a string has another kind");
        switch (expected.Kind)
        {
            case YamlElementKind.Scalar:
                var value = expected.GetString();
                FuzzAssert.Equal(EscapeValue(value), EscapeValue(actual.GetString()), "A string reads back as another value");
                FuzzAssert.True(actual.ScalarStyle is not ScalarStyle.Plain || !ResolvesToNonString(value), $"The string '{EscapeValue(value)}' is written plain, which reads as another type");
                break;

            case YamlElementKind.Sequence:
                FuzzAssert.Equal(expected.GetLength(), actual.GetLength(), "A sequence has another number of items");
                var expectedItems = expected.EnumerateSequence();
                var actualItems = actual.EnumerateSequence();
                while (expectedItems.MoveNext() && actualItems.MoveNext())
                {
                    AssertSameStrings(expectedItems.Current, actualItems.Current);
                }

                break;

            case YamlElementKind.Mapping:
                FuzzAssert.Equal(expected.GetLength(), actual.GetLength(), "A mapping has another number of entries");
                var expectedEntries = expected.EnumerateMapping();
                var actualEntries = actual.EnumerateMapping();
                while (expectedEntries.MoveNext() && actualEntries.MoveNext())
                {
                    AssertSameStrings(expectedEntries.Current.Key, actualEntries.Current.Key);
                    AssertSameStrings(expectedEntries.Current.Value, actualEntries.Current.Value);
                }

                break;
        }
    }

    // A plain scalar that the core schema reads as a null, a boolean or a number, or a YAML 1.1 boolean
    private static bool ResolvesToNonString(string value)
        => Yaml.Serialization.YamlScalar.IsSchemaKeyword(value) || Yaml.Serialization.YamlScalar.ResolvesToNonString(value, YamlSchemaKind.Core);

    // The nodes, with only the part of the scalar style that gives the type: an untagged plain scalar may be a null, a
    // boolean or a number, while any other scalar is a string
    private static string ReadTypedNodes(YamlDocument document)
    {
        var nodes = new List<string>();
        for (var i = 0; i < document.DocumentCount; i++)
        {
            AddTypedNodes(document.GetDocumentRoot(i), nodes);
        }

        return string.Join('\n', nodes);
    }

    private static void AddTypedNodes(YamlElement node, List<string> nodes)
    {
        var properties = (node.Kind is YamlElementKind.Alias || node.Anchor is null ? "" : " &" + node.Anchor) + (node.Tag is null ? "" : " !" + node.Tag);
        switch (node.Kind)
        {
            case YamlElementKind.Alias:
                nodes.Add("=ALI *" + node.Anchor);
                break;

            case YamlElementKind.Scalar:
                var value = node.GetString();
                var typed = node.ScalarStyle is ScalarStyle.Plain && node.Tag is null && Yaml.Serialization.YamlScalar.ResolvesToNonString(value, YamlSchemaKind.Core);
                nodes.Add("=VAL" + properties + (typed ? " typed " : " string ") + EscapeValue(value));
                break;

            case YamlElementKind.Sequence:
                nodes.Add("+SEQ" + (node.IsFlow ? " []" : "") + properties);
                foreach (var item in node.EnumerateSequence())
                {
                    AddTypedNodes(item, nodes);
                }

                nodes.Add("-SEQ");
                break;

            default:
                nodes.Add("+MAP" + (node.IsFlow ? " {}" : "") + properties);
                foreach (var entry in node.EnumerateMapping())
                {
                    AddTypedNodes(entry.Key, nodes);
                    AddTypedNodes(entry.Value, nodes);
                }

                nodes.Add("-MAP");
                break;
        }
    }

    // The reader reads an incomplete line again from its start, so the caller must give it more and more data, as
    // Utf8YamlTokenSource does: a constant number of bytes makes the time quadratic in the length of the line. The input is
    // still cut every few bytes in the lines of usual lengths.
    private static int GetNextAvailableLength(int unconsumed, int chunkSize, int remaining)
    {
        const int MaxLengthReadByChunks = 256;
        var added = unconsumed < MaxLengthReadByChunks ? chunkSize : Math.Max(chunkSize, unconsumed / 8);
        return Math.Min(unconsumed + added, remaining);
    }

    // The positions of the tokens, read in one buffer (chunkSize 0) or in parts like a stream
    private static string ReadUtf8ReaderPositions(byte[] utf8, int chunkSize)
    {
        var tokens = new StringBuilder();
        var state = default(Utf8YamlReaderState);
        var start = 0;
        var available = chunkSize == 0 ? utf8.Length : Math.Min(chunkSize, utf8.Length);
        while (true)
        {
            var isFinalBlock = start + available == utf8.Length;
            var reader = new Utf8YamlReader(utf8.AsSpan(start, available), isFinalBlock, state);
            while (reader.Read())
            {
                tokens.Append(CultureInfo.InvariantCulture, $"{reader.TokenKind} {reader.BufferOffset + reader.TokenStart}+{reader.TokenLength} {(reader.TokenKind is Utf8YamlTokenKind.Scalar ? reader.GetString() : "")}\n");
            }

            if (isFinalBlock)
                return tokens.ToString();

            var consumed = reader.BytesConsumed;
            state = reader.CurrentState;
            start += consumed;
            available = GetNextAvailableLength(available - consumed, chunkSize, utf8.Length - start);
        }
    }

    // Every field of every token, read in one buffer (chunkSize 0) or in parts like a stream, and the error that ends the input
    private static string ReadUtf8ReaderTokens(byte[] utf8, int chunkSize, bool generalPathOnly)
    {
        var tokens = new StringBuilder();
        try
        {
            var state = default(Utf8YamlReaderState);
            var start = 0;
            var available = chunkSize == 0 ? utf8.Length : Math.Min(chunkSize, utf8.Length);
            while (true)
            {
                var isFinalBlock = start + available == utf8.Length;
                var reader = new Utf8YamlReader(utf8.AsSpan(start, available), isFinalBlock, state) { GeneralPathOnly = generalPathOnly };
                while (reader.Read())
                {
                    tokens.Append(CultureInfo.InvariantCulture, $"{reader.TokenKind} {reader.TokenFlags} {reader.BufferOffset + reader.TokenStart}+{reader.TokenLength} i={reader.IndicatorOffset} k={reader.ExplicitKeyIndicatorOffset} a={reader.AnchorStart}+{reader.AnchorLength} t={reader.TagStart}+{reader.TagLength} d={reader.CurrentDepth} {(reader.TokenKind is Utf8YamlTokenKind.Scalar ? reader.GetString() : "")}\n");
                }

                if (isFinalBlock)
                    return tokens.ToString();

                var consumed = reader.BytesConsumed;
                state = reader.CurrentState;
                start += consumed;
                available = GetNextAvailableLength(available - consumed, chunkSize, utf8.Length - start);
            }
        }
        catch (YamlException ex)
        {
            return tokens.Append("error: ").Append(ex.Message).ToString();
        }
    }

    // A value on one line, to compare the nodes line by line
    private static string EscapeValue(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal);

    // The data of a stream: the nodes, their tags and their values, without the styles the text can change
    private static string Represent(YamlStream stream)
    {
        var builder = new StringBuilder();
        foreach (var document in stream)
        {
            builder.Append("+DOC\n");
            if (document.Contents is not null)
            {
                Represent(document.Contents, builder);
            }
        }

        return builder.ToString();

        static void Represent(YamlNode node, StringBuilder builder)
        {
            switch (node)
            {
                case YamlMapping mapping:
                    builder.Append("+MAP ").Append(mapping.Tag).Append('\n');
                    foreach (var entry in mapping)
                    {
                        Represent(entry.Key, builder);
                        if (entry.Value is not null)
                        {
                            Represent(entry.Value, builder);
                        }
                    }

                    builder.Append("-MAP\n");
                    break;

                case YamlSequence sequence:
                    builder.Append("+SEQ ").Append(sequence.Tag).Append('\n');
                    foreach (var item in sequence)
                    {
                        Represent(item, builder);
                    }

                    builder.Append("-SEQ\n");
                    break;

                case YamlValue value:
                    // An untagged scalar has the tag the core schema resolves; "", "~" and "null" are the same null
                    var tag = Schemas.CoreSchema.Instance.ExpandTag(value.Tag is null or "!" ? Schemas.CoreSchema.Instance.GetDefaultTag(value.Scalar) : value.Tag);
                    var text = tag == Schemas.CoreSchema.Instance.ExpandTag("!!null") ? "" : value.Value;
                    builder.Append("=VAL ").Append(tag).Append(' ').Append(EscapeValue(text)).Append('\n');
                    break;
            }
        }
    }

    // A clone of a node holds the same nodes, with the same text and positions, and its aliases resolve to the same nodes.
    // Every node is cloned in a small document, and a sample of them in a larger one.
    // An alias resolves to the last node before it that has its anchor, in its document, as a scan of the nodes finds it
    private static void CheckAliases(YamlDocument document)
    {
        for (var i = 0; i < document.DocumentCount; i++)
        {
            var anchors = new Dictionary<string, int>(StringComparer.Ordinal);
            Check(document.GetDocumentRoot(i), anchors);
        }

        static void Check(YamlElement node, Dictionary<string, int> anchors)
        {
            if (node.Kind is YamlElementKind.Alias)
            {
                var expected = anchors.TryGetValue(node.Anchor!, out var offset) ? offset : -1;
                int actual;
                try
                {
                    actual = node.ResolveAlias().Utf8Offset;
                }
                catch (InvalidOperationException)
                {
                    actual = -1;
                }

                FuzzAssert.Equal(expected, actual, $"The alias '{node.Anchor}' at {node.Start} resolves to another node");
                return;
            }

            if (node.Anchor is { } anchor)
            {
                anchors[anchor] = node.Utf8Offset;
            }

            if (node.Kind is YamlElementKind.Sequence)
            {
                foreach (var item in node.EnumerateSequence())
                {
                    Check(item, anchors);
                }
            }
            else if (node.Kind is YamlElementKind.Mapping)
            {
                foreach (var entry in node.EnumerateMapping())
                {
                    Check(entry.Key, anchors);
                    Check(entry.Value, anchors);
                }
            }
        }
    }

    // The index of a node is the number of UTF-16 characters before it, and its column the ones since the start of its line
    private static void CheckPositions(YamlDocument document, byte[] utf8)
    {
        var nodes = new Stack<YamlElement>();
        for (var i = 0; i < document.DocumentCount; i++)
        {
            nodes.Push(document.GetDocumentRoot(i));
        }

        while (nodes.TryPop(out var node))
        {
            var before = utf8.AsSpan(0, node.Utf8Offset);
            var line = before[(before.LastIndexOfAny((byte)'\r', (byte)'\n') + 1)..];
            if (line.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                line = line[3..];
            }

            FuzzAssert.Equal(Encoding.UTF8.GetCharCount(before), node.Start.Index, "The index of a node is not the number of characters before it");
            FuzzAssert.Equal(Encoding.UTF8.GetCharCount(line), node.Start.Column, "The column of a node is not the number of characters before it on its line");
            if (node.Kind is YamlElementKind.Sequence)
            {
                foreach (var item in node.EnumerateSequence())
                {
                    nodes.Push(item);
                }
            }
            else if (node.Kind is YamlElementKind.Mapping)
            {
                foreach (var entry in node.EnumerateMapping())
                {
                    nodes.Push(entry.Key);
                    nodes.Push(entry.Value);
                }
            }
        }
    }

    private static void CheckClones(YamlDocument document, int seed)
    {
        var nodes = new List<YamlElement>();
        for (var i = 0; i < document.DocumentCount; i++)
        {
            CollectReadOnlyNodes(document.GetDocumentRoot(i), nodes);
        }

        var step = Math.Max(1, nodes.Count / 32);
        for (var i = seed % step; i < nodes.Count; i += step)
        {
            var node = nodes[i];
            var clone = node.Clone();
            var expected = new List<string>();
            var actual = new List<string>();
            DescribeReadOnlyNodes(node, expected);
            DescribeReadOnlyNodes(clone, actual);
            FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', actual), "The clone of a node holds other nodes");
            FuzzAssert.True(clone.Clone() == clone, "The clone of a clone is another node");
        }

        static void CollectReadOnlyNodes(YamlElement node, List<YamlElement> nodes)
        {
            nodes.Add(node);
            if (node.Kind is YamlElementKind.Sequence)
            {
                foreach (var item in node.EnumerateSequence())
                {
                    CollectReadOnlyNodes(item, nodes);
                }
            }
            else if (node.Kind is YamlElementKind.Mapping)
            {
                foreach (var entry in node.EnumerateMapping())
                {
                    CollectReadOnlyNodes(entry.Key, nodes);
                    CollectReadOnlyNodes(entry.Value, nodes);
                }
            }
        }

        static void DescribeReadOnlyNodes(YamlElement node, List<string> lines)
        {
            var descendants = new List<YamlElement>();
            CollectReadOnlyNodes(node, descendants);
            AddReadOnlyNodes(node, lines);
            foreach (var descendant in descendants)
            {
                var target = "";
                if (descendant.Kind is YamlElementKind.Alias)
                {
                    try
                    {
                        target = " -> " + descendant.ResolveAlias().Start;
                    }
                    catch (InvalidOperationException)
                    {
                        target = " -> undefined";
                    }
                }

                lines.Add(FormattableString.Invariant($"{descendant.Start} {descendant.End} {descendant.Utf8Offset}+{descendant.Utf8Length} {EscapeValue(descendant.GetRawText())}{target}"));
            }
        }
    }

    private static void AddReadOnlyNodes(YamlElement node, List<string> nodes)
    {
        var properties = (node.Kind is YamlElementKind.Alias || node.Anchor is null ? "" : " &" + node.Anchor) + (node.Tag is null ? "" : " !" + node.Tag);
        switch (node.Kind)
        {
            case YamlElementKind.Alias:
                nodes.Add("=ALI *" + node.Anchor);
                break;

            case YamlElementKind.Scalar:
                nodes.Add("=VAL" + properties + " " + node.ScalarStyle.ToString() + " " + EscapeValue(node.GetString()));
                break;

            case YamlElementKind.Sequence:
                nodes.Add("+SEQ" + (node.IsFlow ? " []" : "") + properties);
                foreach (var item in node.EnumerateSequence())
                {
                    AddReadOnlyNodes(item, nodes);
                }

                nodes.Add("-SEQ");
                break;

            default:
                nodes.Add("+MAP" + (node.IsFlow ? " {}" : "") + properties);
                foreach (var entry in node.EnumerateMapping())
                {
                    AddReadOnlyNodes(entry.Key, nodes);
                    AddReadOnlyNodes(entry.Value, nodes);
                }

                nodes.Add("-MAP");
                break;
        }
    }

    /// <summary>
    /// A loaded stream that did not change is written as its text, byte for byte. After values change, the text it
    /// writes loads to the same nodes as the stream.
    /// </summary>
    [FuzzTarget("yaml-model-preserving-formatting")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ModelPreservingFormatting(string yaml)
    {
        YamlStream stream;
        try
        {
            stream = YamlStream.Load(new StringReader(yaml), LoadOptions);
        }
        catch (YamlException)
        {
            return;
        }

        FuzzAssert.Equal(yaml, stream.ToStringPreservingFormatting(), "An unchanged stream is not written as its text");

        for (var addedCount = 0; addedCount <= 2; addedCount++)
        {
            ModelPreservingFormattingStructure(yaml, addedCount, BlockScalarRemoval.None);
            ModelPreservingFormattingStructure(yaml, addedCount, BlockScalarRemoval.Scalar);
            ModelPreservingFormattingStructure(yaml, addedCount, BlockScalarRemoval.Next);
        }

        for (var skippedCount = 0; skippedCount <= 2; skippedCount++)
        {
            ModelPreservingFormattingAnchors(yaml, skippedCount);
        }

        ModelPreservingFormattingDocument(yaml);
        for (var kind = 0; kind <= 4; kind++)
        {
            ModelPreservingFormattingValues(yaml, kind);
        }
    }

    /// <summary>
    /// Values are replaced with a plain scalar, a block scalar, or a mapping that ends with a block scalar, whose value must not
    /// include the lines and the comment that follow it.
    /// </summary>
    private static void ModelPreservingFormattingValues(string yaml, int kind)
    {
        var stream = YamlStream.Load(new StringReader(yaml), LoadOptions);
        var changed = 0;
        foreach (var document in stream)
        {
            if (document.Contents is not null)
            {
                changed += ChangeScalars(document.Contents, kind);
            }
        }

        if (changed == 0)
            return;

        var written = stream.ToStringPreservingFormatting();
        YamlStream reloaded;
        try
        {
            reloaded = YamlStream.Load(new StringReader(written), LoadOptions);
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The text written after a change cannot be loaded: {FuzzAssert.Format(written)}", ex);
        }

        FuzzAssert.Equal(Represent(stream), Represent(reloaded), $"The text written after a change loads to different nodes: {FuzzAssert.Format(written)}");

        // Every other untagged scalar value of a mapping becomes a new scalar
        static int ChangeScalars(YamlNode node, int kind)
        {
            var count = 0;
            switch (node)
            {
                case YamlMapping mapping:
                    var index = 0;
                    foreach (var entry in mapping.ToList())
                    {
                        if (entry.Value is YamlValue { Tag: null } && index++ % 2 == 0)
                        {
                            mapping[entry.Key] = CreateValue(index, kind);
                            count++;
                        }
                        else if (entry.Value is not null)
                        {
                            count += ChangeScalars(entry.Value, kind);
                        }
                    }

                    break;

                case YamlSequence sequence:
                    foreach (var item in sequence)
                    {
                        count += ChangeScalars(item, kind);
                    }

                    break;
            }

            return count;
        }

        static YamlNode CreateValue(int index, int kind) => kind switch
        {
            0 => new YamlValue("new value " + index.ToString(CultureInfo.InvariantCulture)),
            1 => new YamlValue("new\nvalue\n") { Style = ScalarStyle.Literal },
            2 => new YamlValue("new\nvalue\n\n") { Style = ScalarStyle.Folded },
            3 => new YamlMapping { { new YamlValue("first"), new YamlValue("one") }, { new YamlValue("last"), new YamlValue("new\n\n") { Style = ScalarStyle.Literal } } },
            _ => new YamlMapping { { new YamlValue("last"), new YamlValue("new") { Style = ScalarStyle.Literal } } },
        };
    }

    /// <summary>
    /// One node out of three is changed or replaced where it is: the keys, the values and the items, in the block and the flow
    /// collections. The text written after the changes loads to the same nodes.
    /// </summary>
    [FuzzTarget("yaml-model-preserving-formatting-nodes")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ModelPreservingFormattingNodes(string yaml)
    {
        foreach (var change in Enum.GetValues<NodeChange>())
        {
            for (var skippedCount = 0; skippedCount <= 2; skippedCount++)
            {
                YamlStream stream;
                try
                {
                    stream = YamlStream.Load(new StringReader(yaml), LoadOptions);
                }
                catch (YamlException)
                {
                    return;
                }

                var index = 2 - skippedCount;
                foreach (var document in stream)
                {
                    if (document.Contents is not null && ChangeNode(document.Contents, change, isKey: false, ref index) is { } replacement)
                    {
                        document.Contents = replacement;
                    }
                }

                // The changes add nested nodes and expand aliases
                var options = new YamlSerializerOptions { MaxDepth = 100, MaxAliasExpansionNodeCount = 1_000_000 };
                var written = stream.ToStringPreservingFormatting();
                YamlStream reloaded;
                try
                {
                    reloaded = YamlStream.Load(new StringReader(written), options);
                }
                catch (YamlException ex)
                {
                    throw new FuzzAssertionException($"The text written after the change {change} cannot be loaded: {FuzzAssert.Format(written)}", ex);
                }

                FuzzAssert.Equal(Represent(stream), Represent(reloaded), $"The text written after the change {change} loads to different nodes: {FuzzAssert.Format(written)}");
            }
        }

        // Changes the node, or returns the node that replaces it
        static YamlNode? ChangeNode(YamlNode node, NodeChange change, bool isKey, ref int index)
        {
            if (++index % 3 == 0)
            {
                var name = "new " + index.ToString(CultureInfo.InvariantCulture);
                switch (change)
                {
                    case NodeChange.ReplaceWithText when !isKey:
                        return new YamlValue(name + "\nlast");
                    case NodeChange.ReplaceWithIndentedText when !isKey:
                        return new YamlValue("  " + name + "\nlast\n");
                    case NodeChange.ReplaceWithFlowCharacters when !isKey:
                        return new YamlValue(name + ", a]}");
                    case NodeChange.ReplaceWithSequence when !isKey:
                        return new YamlSequence { new YamlMapping { { new YamlValue("a"), new YamlValue(name) }, { new YamlValue("b"), new YamlValue("c") } }, new YamlValue("d") };
                    case NodeChange.ReplaceWithMapping when !isKey:
                        return new YamlMapping { { new YamlValue("a"), new YamlValue(name) }, { new YamlValue("b"), new YamlValue("c\n") { Style = ScalarStyle.Literal } } };
                    case NodeChange.Clear when node is YamlMapping mapping:
                        mapping.Clear();
                        return null;
                    case NodeChange.Clear when node is YamlSequence sequence:
                        sequence.Clear();
                        return null;
                    case NodeChange.Anchor:
                        node.Anchor = node.Anchor is null ? "fuzz" : null;
                        break;
                    case NodeChange.Style when node is YamlMapping mapping:
                        mapping.Style = mapping.Style is YamlStyle.Flow ? YamlStyle.Block : YamlStyle.Flow;
                        break;
                    case NodeChange.Style when node is YamlSequence sequence:
                        sequence.Style = sequence.Style is YamlStyle.Flow ? YamlStyle.Block : YamlStyle.Flow;
                        break;
                    case NodeChange.Value when node is YamlValue value:
                        value.Value = name;
                        break;
                    case NodeChange.MultiLineValue when node is YamlValue value:
                        value.Value = name + "\nlast\n";
                        break;
                    case NodeChange.LiteralValue when node is YamlValue value:
                        value.Value = name + "\n";
                        value.Style = ScalarStyle.Literal;
                        break;
                    case NodeChange.LongValue when node is YamlValue value:
                        value.Value = name + new string('x', 1024);
                        break;
                    case NodeChange.AddLiteral when node is YamlMapping mapping && !mapping.ContainsKey(name):
                        mapping.Add(new YamlValue(name), new YamlValue("a\n") { Style = ScalarStyle.Literal });
                        break;
                    case NodeChange.AddLiteral when node is YamlSequence sequence:
                        sequence.Add(new YamlValue("a\n") { Style = ScalarStyle.Literal });
                        break;
                }
            }

            switch (node)
            {
                case YamlMapping mapping:
                    foreach (var (key, value) in mapping.ToList())
                    {
                        ChangeNode(key, change, isKey: true, ref index);
                        if (value is not null && ChangeNode(value, change, isKey: false, ref index) is { } replacement)
                        {
                            mapping[key] = replacement;
                        }
                    }

                    break;

                case YamlSequence sequence:
                    for (var i = 0; i < sequence.Count; i++)
                    {
                        if (ChangeNode(sequence[i], change, isKey: false, ref index) is { } replacement)
                        {
                            sequence[i] = replacement;
                        }
                    }

                    break;
            }

            return null;
        }
    }

    private enum NodeChange
    {
        ReplaceWithText,
        ReplaceWithIndentedText,
        ReplaceWithFlowCharacters,
        ReplaceWithSequence,
        ReplaceWithMapping,
        Clear,
        Anchor,
        Style,
        Value,
        MultiLineValue,
        LiteralValue,
        LongValue,
        AddLiteral,
    }

    /// <summary>
    /// Entries whose value has the anchor of a node of the text are inserted in the mappings, before, between and after the
    /// entries of the text: an alias of the text must keep the value of the node it was loaded from.
    /// </summary>
    private static void ModelPreservingFormattingAnchors(string yaml, int skippedCount)
    {
        var stream = YamlStream.Load(new StringReader(yaml), LoadOptions);
        foreach (var document in stream)
        {
            var anchors = new List<string>();
            var mappings = new List<YamlMapping>();
            if (document.Contents is not null)
            {
                Collect(document.Contents, anchors, mappings);
            }

            for (var i = 0; i < mappings.Count && anchors.Count > 0; i++)
            {
                var key = "added " + i.ToString(CultureInfo.InvariantCulture);
                if (mappings[i].ContainsKey(key))
                    continue;

                mappings[i].Insert(Math.Min(skippedCount, mappings[i].Count), new(new YamlValue(key), new YamlValue("value " + i.ToString(CultureInfo.InvariantCulture)) { Anchor = anchors[i % anchors.Count] }));
            }
        }

        var written = stream.ToStringPreservingFormatting();
        YamlStream reloaded;
        try
        {
            reloaded = YamlStream.Load(new StringReader(written), LoadOptions);
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The text written after the anchors were added cannot be loaded: {FuzzAssert.Format(written)}", ex);
        }

        FuzzAssert.Equal(Represent(stream), Represent(reloaded), $"The text written after the anchors were added loads to different nodes: {FuzzAssert.Format(written)}");

        static void Collect(YamlNode node, List<string> anchors, List<YamlMapping> mappings)
        {
            if (node.Anchor is { Length: > 0 } anchor)
            {
                anchors.Add(anchor);
            }

            switch (node)
            {
                case YamlMapping mapping:
                    mappings.Add(mapping);
                    foreach (var entry in mapping)
                    {
                        Collect(entry.Key, anchors, mappings);
                        if (entry.Value is not null)
                        {
                            Collect(entry.Value, anchors, mappings);
                        }
                    }

                    break;

                case YamlSequence sequence:
                    foreach (var item in sequence)
                    {
                        Collect(item, anchors, mappings);
                    }

                    break;
            }
        }
    }

    // The end marker and the %TAG directives of the first document change: they are written like WriteTo writes them
    private static void ModelPreservingFormattingDocument(string yaml)
    {
        foreach (var changesTags in (bool[])[false, true])
        {
            var stream = YamlStream.Load(new StringReader(yaml), LoadOptions);
            if (stream.Count == 0)
                return;

            FuzzAssert.Equal(yaml, stream.ToStringPreservingFormatting(), "An unchanged stream is not written as its text");
            if (changesTags)
            {
                var tags = stream[0].DocumentStart.Tags!;
                if (tags.Contains("!fuzz!"))
                    return;

                tags.Add(new TagDirective("!fuzz!", "tag:fuzz,2026:"));
            }
            else
            {
                stream[0].DocumentEnd = new DocumentEnd(isImplicit: !stream[0].DocumentEnd.IsImplicit);
            }

            string expected;
            try
            {
                expected = Save(stream);
            }
            catch (YamlException)
            {
                return;
            }

            FuzzAssert.Equal(expected.ReplaceLineEndings("\n"), stream.ToStringPreservingFormatting().ReplaceLineEndings("\n"), "A change of the document is not written");
        }
    }

    /// <summary>
    /// Entries are added to the mappings, the entry after a nested collection is removed, and items are added to the
    /// sequences, and the first block scalar of a collection or the node after it is removed: the edits of a collection and the ones of its parent can start at the same position of the text. The
    /// text written after the changes loads to the same nodes.
    /// </summary>
    private static void ModelPreservingFormattingStructure(string yaml, int addedCount, BlockScalarRemoval removal)
    {
        var stream = YamlStream.Load(new StringReader(yaml), LoadOptions);
        var visited = new HashSet<YamlNode>(ReferenceEqualityComparer.Instance);
        var changed = 0;
        foreach (var document in stream)
        {
            if (document.Contents is not null)
            {
                changed += ChangeStructure(document.Contents, visited, addedCount, removal);
            }
        }

        if (changed == 0)
            return;

        var written = stream.ToStringPreservingFormatting();
        YamlStream reloaded;
        try
        {
            reloaded = YamlStream.Load(new StringReader(written), LoadOptions);
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The text written after the entries changed cannot be loaded: {FuzzAssert.Format(written)}", ex);
        }

        FuzzAssert.Equal(Represent(stream), Represent(reloaded), $"The text written after the entries changed loads to different nodes: {FuzzAssert.Format(written)}");

        // The nested collections are changed first, then the entries of their parent
        static int ChangeStructure(YamlNode node, HashSet<YamlNode> visited, int addedCount, BlockScalarRemoval removal)
        {
            if (!visited.Add(node))
                return 0;

            var count = 0;
            switch (node)
            {
                case YamlMapping mapping:
                    var entries = mapping.ToList();
                    YamlNode? removed = null;
                    for (var i = 0; i < entries.Count; i++)
                    {
                        if (entries[i].Value is { } value)
                        {
                            count += ChangeStructure(value, visited, addedCount, removal);
                            if (removed is null && value is YamlContainer && i + 1 < entries.Count)
                            {
                                removed = entries[i + 1].Key;
                            }
                        }
                    }

                    if (removal is not BlockScalarRemoval.None)
                    {
                        var index = FindRemoved([.. entries.Select(entry => entry.Value ?? entry.Key)], removal);
                        removed = index < 0 ? null : entries[index].Key;
                    }

                    if (removed is not null)
                    {
                        mapping.Remove(removed);
                        count++;
                    }

                    for (var i = 0; i < addedCount; i++)
                    {
                        mapping.Add(new YamlValue(CreateAddedKey(mapping, visited.Count)), new YamlValue("value"));
                        count++;
                    }

                    break;

                case YamlSequence sequence:
                    foreach (var item in sequence.ToList())
                    {
                        count += ChangeStructure(item, visited, addedCount, removal);
                    }

                    var removedIndex = FindRemoved([.. sequence], removal);
                    if (removedIndex >= 0)
                    {
                        sequence.RemoveAt(removedIndex);
                        count++;
                    }

                    for (var i = 0; i < addedCount; i++)
                    {
                        sequence.Add(new YamlValue("added " + visited.Count.ToString(CultureInfo.InvariantCulture)));
                        count++;
                    }

                    break;
            }

            return count;
        }

        // The first block scalar, or the node after it. A collection whose last node is removed is not written as an empty one.
        static int FindRemoved(List<YamlNode> nodes, BlockScalarRemoval removal)
        {
            var index = removal is BlockScalarRemoval.None || nodes.Count < 2 ? -1 : nodes.FindIndex(node => node is YamlValue { Style: ScalarStyle.Literal or ScalarStyle.Folded });
            if (index >= 0 && removal is BlockScalarRemoval.Next)
            {
                index++;
            }

            return index < nodes.Count ? index : -1;
        }

        // A key that no scalar key of the mapping has: a duplicated key would not load back to the same nodes
        static string CreateAddedKey(YamlMapping mapping, int index)
        {
            var key = "added " + index.ToString(CultureInfo.InvariantCulture);
            while (mapping.Keys.Any(existing => existing is YamlValue value && value.Value == key))
            {
                key += "+";
            }

            return key;
        }
    }

    private enum BlockScalarRemoval
    {
        None,
        Scalar,
        Next,
    }

    private static ParserResult ReadUtf8ReaderNodes(byte[] utf8)
    {
        var events = new List<string>();
        try
        {
            var reader = new Utf8YamlReader(utf8);
            while (reader.Read())
            {
                var properties = (reader.AnchorStart < 0 ? "" : " &" + Encoding.UTF8.GetString(reader.AnchorName)) + (reader.TagStart < 0 ? "" : " !" + reader.GetTag());
                switch (reader.TokenKind)
                {
                    case Utf8YamlTokenKind.DocumentStart:
                        events.Add(reader.TokenLength == 0 ? "+DOC" : "+DOC ---");
                        break;
                    case Utf8YamlTokenKind.DocumentEnd:
                        events.Add(reader.TokenLength == 0 ? "-DOC" : "-DOC ...");
                        break;
                    case Utf8YamlTokenKind.MappingStart:
                        events.Add("+MAP" + (reader.IsFlow ? " {}" : "") + properties);
                        break;
                    case Utf8YamlTokenKind.MappingEnd:
                        events.Add("-MAP");
                        break;
                    case Utf8YamlTokenKind.SequenceStart:
                        events.Add("+SEQ" + (reader.IsFlow ? " []" : "") + properties);
                        break;
                    case Utf8YamlTokenKind.SequenceEnd:
                        events.Add("-SEQ");
                        break;
                    case Utf8YamlTokenKind.Alias:
                        events.Add("=ALI *" + Encoding.UTF8.GetString(reader.AnchorName));
                        break;
                    case Utf8YamlTokenKind.Scalar:
                        var value = reader.GetString();
                        FuzzAssert.True(reader.ValueEquals(Encoding.UTF8.GetBytes(value)), "ValueEquals does not match GetString");
                        events.Add("=VAL" + properties + " " + reader.ScalarStyle.ToString() + " " + EscapeValue(value));
                        break;
                }
            }
        }
        catch (YamlException ex)
        {
            return new ParserResult(string.Join('\n', events), ex.Message);
        }

        return new ParserResult(string.Join('\n', events), Error: null);
    }

    // The tokens, the indicators and the properties do not overlap, and the gaps between them hold only whitespace, line
    // breaks and comments.
    private static string? CheckUtf8ReaderTokenCoverage(byte[] utf8)
    {
        var spans = new List<(int Start, int Length)>();
        var reader = new Utf8YamlReader(utf8);
        while (reader.Read())
        {
            FuzzAssert.True(reader.TokenStart >= 0 && reader.TokenLength >= 0 && reader.TokenStart + reader.TokenLength <= utf8.Length, $"The token {reader.TokenKind} is outside the input");
            AddSpan(spans, reader.TokenStart, reader.TokenLength);
            AddSpan(spans, reader.IndicatorOffset, 1);
            AddSpan(spans, reader.ExplicitKeyIndicatorOffset, 1);
            AddSpan(spans, reader.AnchorStart, reader.AnchorLength);
            AddSpan(spans, reader.TagStart, reader.TagLength);
        }

        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        var position = 0;
        foreach (var (start, length) in spans)
        {
            if (start < position)
                return string.Create(CultureInfo.InvariantCulture, $"the span at {start} overlaps the previous span, which ends at {position}");

            if (!IsTrivia(utf8.AsSpan(position, start - position)))
                return string.Create(CultureInfo.InvariantCulture, $"the gap {position}..{start} is not trivia");

            position = start + length;
        }

        return IsTrivia(utf8.AsSpan(position)) ? null : string.Create(CultureInfo.InvariantCulture, $"the gap {position}..{utf8.Length} is not trivia");

        static void AddSpan(List<(int Start, int Length)> spans, int start, int length)
        {
            if (start >= 0 && length > 0)
            {
                spans.Add((start, length));
            }
        }

        static bool IsTrivia(ReadOnlySpan<byte> gap)
        {
            for (var i = 0; i < gap.Length; i++)
            {
                switch (gap[i])
                {
                    case (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n':
                        break;

                    case (byte)'#':
                        while (i + 1 < gap.Length && gap[i + 1] is not ((byte)'\r' or (byte)'\n'))
                        {
                            i++;
                        }

                        break;

                    default:
                        return false;
                }
            }

            return true;
        }
    }

    [FuzzTarget("yaml-parser")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parser(ReadOnlySpan<byte> data)
    {
        var yaml = FuzzText.Decode(data);

        // Parser.CreateParser reads a StreamReader by blocks, with Utf8YamlReader. A stream that returns a few bytes per
        // read makes it continue in a new buffer at every position. The byte order mark is kept as a character, like the
        // string parser sees it.
        var expected = ReadEvents(Yaml.Parser.CreateParser(new StringReader(yaml)));
        if (Utf8.IsValid(data))
        {
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            using var reader = new StreamReader(new TrickleStream(data.ToArray()), encoding, detectEncodingFromByteOrderMarks: false, bufferSize: 16);
            FuzzAssert.Equal(expected, ReadEvents(Yaml.Parser.CreateParser(reader)), "The string and StreamReader buffers produce different events");

            // Another reader than a StringReader or a StreamReader is read one line at a time
            FuzzAssert.Equal(expected, ReadEvents(Yaml.Parser.CreateParser(new LineReader(yaml))), "The string and the reader read line by line produce different events");

            // The parser of a stream reads its bytes, whole from a seekable stream or by blocks from another one. Its byte
            // order mark is not a character, which the parsers above keep, so the positions are compared without one.
            if (!data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                FuzzAssert.Equal(expected, ReadEvents(Yaml.Parser.CreateParser(new MemoryStream(data.ToArray()))), "The parser of a seekable stream produces different events");
                FuzzAssert.Equal(expected, ReadEvents(Yaml.Parser.CreateParser(new TrickleStream(data.ToArray()))), "The parser of a stream read by blocks produces different events");
            }
        }

        // The parser computes the locations of the tokens of a batch together: they are the ones computed for each token
        FuzzAssert.Equal(ReadTokenLocations(new Utf8YamlTokenSource(yaml, new Utf8YamlReaderOptions(), sourceName: null)), ReadTokenLocations(new Utf8YamlTokenSource(yaml, new Utf8YamlReaderOptions(), sourceName: null, poolsBuffer: true) { ComputesMarksByBatch = true }), "The locations computed by batch are not the locations of each token");
        CheckLocationsResolvedAfterTheRead(yaml);
    }

    // The source gives back the pooled copy of the text when it is done: a deferred location resolved afterward encodes the
    // text again, and is the location resolved while the text was read
    private static void CheckLocationsResolvedAfterTheRead(string yaml)
    {
        var source = new Utf8YamlTokenSource(yaml, new Utf8YamlReaderOptions(), sourceName: null, poolsBuffer: true);
        if (!source.KeepsWholeInput)
            return;

        var locations = new List<(YamlLocation Location, string Start, string End)>();
        try
        {
            while (source.Read())
            {
                var location = source.TokenLocation;
                locations.Add((location, FormatMark(location.Start), FormatMark(location.End)));
            }
        }
        catch (YamlException)
        {
        }
        finally
        {
            source.ReturnPooledBuffers();
        }

        for (var i = locations.Count - 1; i >= 0; i--)
        {
            var (location, start, end) = locations[i];
            FuzzAssert.Equal(start, FormatMark(location.Start), $"The start of the token {i} resolved after the read is not the one resolved while reading");
            FuzzAssert.Equal(end, FormatMark(location.End), $"The end of the token {i} resolved after the read is not the one resolved while reading");
        }
    }

    // The events of a token source and their locations, and the error that ends the input
    private static string ReadTokenLocations(Utf8YamlTokenSource source)
    {
        var result = new StringBuilder();
        try
        {
            while (source.Read())
            {
                var current = source.CreateEvent();
                result.Append(CultureInfo.InvariantCulture, $"{current} {current.Start.Index}:{current.Start.Line}:{current.Start.Column}..{current.End.Index}:{current.End.Line}:{current.End.Column}\n");
            }

            var end = source.Start;
            result.Append(CultureInfo.InvariantCulture, $"end {end.Index}:{end.Line}:{end.Column}\n");
        }
        catch (YamlException ex)
        {
            result.Append("error: ").Append(ex.Message);
        }
        finally
        {
            source.ReturnPooledBuffers();
        }

        return result.ToString();
    }

    [FuzzTarget("yaml-syntax-tree")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SyntaxTree(string yaml)
    {
        var parserError = ReadEvents(Yaml.Parser.CreateParser(new StringReader(yaml))).Error;

        YamlSyntaxTree tree;
        try
        {
            tree = YamlSyntaxTree.Parse(yaml);
        }
        catch (YamlException ex)
        {
            // The syntax tree and the parser read the text with the same reader
            FuzzAssert.True(parserError is not null, $"The syntax tree rejects YAML that the parser accepts: {ex.Message}");
            return;
        }

        FuzzAssert.True(parserError is null, $"The syntax tree accepts YAML that the parser rejects: {parserError}");
        FuzzAssert.Equal(yaml, tree.ToFullString(), "The syntax tree does not round-trip");
        var previousStart = 0;
        var covered = new bool[yaml.Length];
        foreach (var token in tree.Tokens)
        {
            var start = token.Span.Start.Index;
            var end = token.Span.End.Index;
            FuzzAssert.True(start >= 0 && start <= end && end <= yaml.Length, $"The span of the token {token} is outside the text ({yaml.Length} characters)");
            FuzzAssert.True(start >= previousStart, $"The token {token} starts before the previous token");
            FuzzAssert.Equal(yaml[start..end], token.Text, $"The text of the token {token} does not match its span");
            covered.AsSpan(start, end - start).Fill(value: true);
            previousStart = start;
        }

        // The tokens and the trivia cover the text, but the byte order marks
        for (var i = 0; i < yaml.Length; i++)
        {
            FuzzAssert.True(covered[i] || yaml[i] == '\uFEFF', $"The character at {i} is not covered by a token");
        }

        // Sorting the tokens, and reading the trivia from the text they do not cover, gives the same tree
        var tokens = FormatTokens(tree.Tokens);
        FuzzAssert.Equal(tokens, FormatTokens(YamlSyntaxTree.Parse(yaml, options: null, sortsTokens: true).Tokens), "The tokens read in source order and the sorted tokens are different");

        var withoutTrivia = YamlSyntaxTree.Parse(yaml, new YamlSyntaxOptions { IncludeTrivia = false });
        FuzzAssert.False(withoutTrivia.Tokens.Any(token => IsTrivia(token.Kind)), "The syntax tree contains trivia although it is excluded");
        FuzzAssert.Equal(FormatTokens(tree.Tokens.Where(token => !IsTrivia(token.Kind))), FormatTokens(withoutTrivia.Tokens), "Excluding the trivia changes the other tokens");
        FuzzAssert.Equal(tree.Root.Span.ToString(), withoutTrivia.Root.Span.ToString(), "Excluding the trivia changes the span of the root node");

        // The tokens of a small document are read into a list that the next parse reuses: the tree keeps its own copy
        FuzzAssert.Equal(tokens, FormatTokens(tree.Tokens), "Parsing another tree changes the tokens of a tree");
    }

    /// <summary>
    /// A byte order mark is a document prefix, which can repeat (YAML 1.2 §9.2). Utf8YamlReader reads the byte order marks
    /// that follow each other at the start of a line as prefixes.
    /// </summary>
    private static bool HasRepeatedByteOrderMark(string yaml)
    {
        var index = yaml.IndexOf("\uFEFF\uFEFF", StringComparison.Ordinal);
        while (index >= 0)
        {
            if (index == 0 || yaml[index - 1] is '\n' or '\r')
                return true;

            index = yaml.IndexOf("\uFEFF\uFEFF", index + 1, StringComparison.Ordinal);
        }

        return false;
    }

    private static bool IsTrivia(YamlSyntaxKind kind) => kind is YamlSyntaxKind.WhitespaceTrivia or YamlSyntaxKind.NewLineTrivia or YamlSyntaxKind.CommentTrivia;

    private static string FormatTokens(IEnumerable<YamlSyntaxToken> tokens) => string.Join('\n', tokens.Select(token => FormattableString.Invariant($"{token.Kind} {token.Span.Start.Index}:{token.Span.Start.Line}:{token.Span.Start.Column}..{token.Span.End.Index}:{token.Span.End.Line}:{token.Span.End.Column} {token.Text}")));

    [FuzzTarget("yaml-model")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Model(string yaml)
    {
        YamlStream stream;
        try
        {
            stream = YamlStream.Load(new StringReader(yaml), LoadOptions);
        }
        catch (YamlException)
        {
            return;
        }

        foreach (var document in stream)
        {
            AssertStringLookups(document.Contents, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance));
        }

        AssertSameAliases(stream, yaml);
        AssertChangedKeys(YamlStream.Load(new StringReader(yaml), LoadOptions));
        AssertRemovedKeys(YamlStream.Load(new StringReader(yaml), LoadOptions));
        AssertFlowStyle(YamlStream.Load(new StringReader(yaml), LoadOptions));
        AssertLatin1(stream);

        // The aliases do not build a model deeper than the limit of the text
        FuzzAssert.True(GetDepth(stream) <= LoadOptions.MaxDepth, "The model is deeper than MaxDepth");

        // A long text counts for several nodes of the limit of the aliases, so the copies have at most 256 characters per node
        FuzzAssert.True(GetTextLength(stream) <= yaml.Length + (256L * LoadOptions.MaxAliasExpansionNodeCount), "The aliases create more text than the limit");

        // The events can be enumerated several times
        var events = stream.EnumerateEvents();
        FuzzAssert.Equal(events.Count(), events.Count(), "The second enumeration gives another number of events");

        var saved = Save(stream);
        YamlStream reloaded;
        try
        {
            reloaded = YamlStream.Load(new StringReader(saved), LoadOptions);
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The saved YAML cannot be loaded: {FuzzAssert.Format(saved)}", ex);
        }

        FuzzAssert.Equal(saved, Save(reloaded), "Saving the reloaded stream gives a different text");

        // ToString removes a line break of the text, but nothing of the values
        AssertReadsAs(Represent(reloaded), stream.ToString(), "ToString changes the nodes");

        // The emitter writes the nodes directly: the text is the one of their events, for the stream, its documents and their
        // root nodes, with the default settings and with a narrow width that breaks the lines
        var models = new List<IYamlModelNode> { stream };
        foreach (var document in stream)
        {
            models.Add(document);
            if (document.Contents is not null)
            {
                models.Add(document.Contents);
            }
        }

        foreach (var model in models)
        {
            foreach (var bestWidth in (int[])[int.MaxValue, 12])
            {
                FuzzAssert.Equal(WriteModel(model, bestWidth, writesEvents: true), WriteModel(model, bestWidth, writesEvents: false), "Writing the nodes directly gives another text than writing their events");
            }
        }

        // The scan of the nodes, which skips the walk of a document without a tag that needs a directive, gives the
        // directives of the walk
        foreach (var document in stream)
        {
            foreach (var keepDeclared in (bool[])[false, true])
            {
                var expected = YamlModelText.GetTagDirectives(document.Contents, document.DocumentStart.Tags, keepDeclared, out _, scansNodesFirst: false);
                var actual = YamlModelText.GetTagDirectives(document.Contents, document.DocumentStart.Tags, keepDeclared, out _);
                FuzzAssert.Equal(FormatTagDirectives(expected), FormatTagDirectives(actual), "The scan of the nodes gives other directives than the walk");
            }
        }

        static string? FormatTagDirectives(TagDirectiveCollection? tags) => tags is null ? null : string.Join(' ', tags.Select(tag => tag.Handle + "=" + tag.Prefix));
    }

    private static string WriteModel(IYamlModelNode model, int bestWidth, bool writesEvents)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            YamlModelText.WriteTo(model, new Emitter(writer, bestWidth: bestWidth), suppressDocumentTags: false, declaredTags: null, writesEvents);
        }
        catch (YamlException ex)
        {
            return writer + "<" + ex.GetType().Name + ": " + ex.Message + ">";
        }

        return writer.ToString();
    }

    // The copy that the model makes for an alias is the node that the read-only document resolves it to
    private static void AssertSameAliases(YamlStream stream, string yaml)
    {
        // The reader and the parser read repeated byte order marks differently, and a lone surrogate is not UTF-8
        if (HasRepeatedByteOrderMark(yaml) || !Utf8.IsValid(Encoding.UTF8.GetBytes(yaml)) || Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(yaml)) != yaml)
            return;

        using var readOnly = YamlDocument.Parse(yaml);
        FuzzAssert.Equal(stream.Count, readOnly.DocumentCount, "The model and the read-only document have different numbers of documents");
        for (var i = 0; i < stream.Count; i++)
        {
            if (stream[i].Contents is { } contents)
            {
                Check(contents, readOnly.GetDocumentRoot(i));
            }
        }

        static void Check(YamlNode node, YamlElement element)
        {
            if (element.Kind is YamlElementKind.Alias)
            {
                element = element.ResolveAlias();
            }

            switch (node)
            {
                case YamlValue value:
                    FuzzAssert.Equal(YamlElementKind.Scalar, element.Kind, "The model and the read-only document have different nodes");
                    FuzzAssert.Equal(element.GetString(), value.Value, "The model and the read-only document have different values");
                    break;

                case YamlSequence sequence:
                    FuzzAssert.Equal(YamlElementKind.Sequence, element.Kind, "The model and the read-only document have different nodes");
                    FuzzAssert.Equal(element.GetLength(), sequence.Count, "The model and the read-only document have different sequences");
                    var index = 0;
                    foreach (var item in element.EnumerateSequence())
                    {
                        Check(sequence[index++], item);
                    }

                    break;

                case YamlMapping mapping:
                    FuzzAssert.Equal(YamlElementKind.Mapping, element.Kind, "The model and the read-only document have different nodes");
                    FuzzAssert.Equal(element.GetLength(), mapping.Count, "The model and the read-only document have different mappings");
                    var entryIndex = 0;
                    foreach (var entry in element.EnumerateMapping())
                    {
                        var (key, value) = mapping[entryIndex++];
                        Check(key, entry.Key);
                        Check(value!, entry.Value);
                    }

                    break;
            }
        }
    }

    // The lookups find the keys by their current text: the keys are changed after they were looked up
    private static void AssertChangedKeys(YamlStream stream)
    {
        var pending = new Stack<YamlNode>(stream.Select(document => document.Contents).OfType<YamlNode>());
        while (pending.TryPop(out var node))
        {
            if (node is YamlSequence sequence)
            {
                foreach (var item in sequence)
                {
                    pending.Push(item);
                }
            }
            else if (node is YamlMapping mapping)
            {
                AssertStringLookups(mapping, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance));
                foreach (var (key, value) in mapping.ToList())
                {
                    if (key is YamlValue scalar && mapping.Count < 64)
                    {
                        var previous = scalar.Value;
                        scalar.Value = "renamed " + previous;
                        FuzzAssert.True(mapping.ContainsKey(scalar.Value), $"The renamed key {FuzzAssert.Format(scalar.Value)} is not found");
                        FuzzAssert.Equal(mapping.Keys.OfType<YamlValue>().Any(other => other.Value == previous), mapping.ContainsKey(previous), "The previous text of a renamed key is found");
                    }

                    pending.Push(key);
                    if (value is not null)
                    {
                        pending.Push(value);
                    }
                }

                AssertStringLookups(mapping, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance));
            }
        }
    }

    // The lookups find the keys that follow the removed ones, whether they use the index of the mapping or a search
    private static void AssertRemovedKeys(YamlStream stream)
    {
        foreach (var node in GetNodes(stream).OfType<YamlMapping>().Where(mapping => mapping.Count < 64).ToList())
        {
            while (node.Keys.OfType<YamlValue>().FirstOrDefault() is { } key)
            {
                var expected = node.Count - 1;
                FuzzAssert.True(node.Remove(key.Value), $"The key {FuzzAssert.Format(key.Value)} is not removed");
                FuzzAssert.Equal(expected, node.Count, "Removing a key removes another number of entries");
                AssertStringLookups(node, new HashSet<YamlNode>(node.SelectMany(entry => new[] { entry.Key, entry.Value }).OfType<YamlNode>(), ReferenceEqualityComparer.Instance));
            }
        }
    }

    // The flow style keeps the nodes and their values: a null without text is not an empty string
    private static void AssertFlowStyle(YamlStream stream)
    {
        var expected = Represent(stream);
        foreach (var container in GetNodes(stream).OfType<YamlContainer>())
        {
            container.Style = YamlStyle.Flow;
        }

        AssertReadsAs(expected, Save(stream), "The flow style changes the nodes");
    }

    // An encoding that is not a Unicode encoding keeps every character. A name has no escape: it is an error.
    private static void AssertLatin1(YamlStream stream)
    {
        var output = new MemoryStream();
        using (var writer = new StreamWriter(output, Encoding.Latin1, leaveOpen: true) { NewLine = "\n" })
        {
            try
            {
                stream.WriteTo(writer);
            }
            catch (YamlException) when (GetNodes(stream).Any(node => node.Anchor is { } anchor && anchor.Any(c => c > 0xFF)))
            {
                return;
            }
        }

        AssertReadsAs(Represent(stream), Encoding.Latin1.GetString(output.ToArray()), "The encoding of the output changes the nodes");
    }

    private static void AssertReadsAs(string expected, string yaml, string message)
    {
        YamlStream reloaded;
        try
        {
            reloaded = YamlStream.Load(new StringReader(yaml), LoadOptions);
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"{message}: the YAML cannot be loaded: {FuzzAssert.Format(yaml)}", ex);
        }

        FuzzAssert.Equal(expected, Represent(reloaded), $"{message}: {FuzzAssert.Format(yaml)}");
    }

    private static List<YamlNode> GetNodes(YamlStream stream)
    {
        var nodes = stream.Select(document => document.Contents).OfType<YamlNode>().ToList();
        for (var i = 0; i < nodes.Count; i++)
        {
            nodes.AddRange(GetChildren(nodes[i]));
        }

        return nodes;
    }

    private static int GetDepth(YamlStream stream)
    {
        var depth = 0;
        var level = stream.Select(document => document.Contents).OfType<YamlContainer>().ToList();
        while (level.Count > 0)
        {
            depth++;
            level = level.SelectMany(GetChildren).OfType<YamlContainer>().ToList();
        }

        return depth;
    }

    private static long GetTextLength(YamlStream stream)
    {
        var length = 0L;
        var pending = new Stack<YamlNode>(stream.Select(document => document.Contents).OfType<YamlNode>());
        while (pending.TryPop(out var node))
        {
            length += (node as YamlValue)?.Value?.Length ?? 0;
            foreach (var child in GetChildren(node))
            {
                pending.Push(child);
            }
        }

        return length;
    }

    private static IEnumerable<YamlNode> GetChildren(YamlNode node) => node switch
    {
        YamlSequence sequence => sequence,
        YamlMapping mapping => mapping.SelectMany(entry => new[] { entry.Key, entry.Value }).OfType<YamlNode>(),
        _ => [],
    };

    // A lookup by text finds the value of the first scalar key with this text, whatever the size of the mapping
    private static void AssertStringLookups(YamlNode? node, HashSet<YamlNode> visited)
    {
        if (node is null || !visited.Add(node))
            return;

        switch (node)
        {
            case YamlMapping mapping:
                var entries = mapping.ToList();
                foreach (var entry in entries)
                {
                    if (entry.Key is YamlValue key)
                    {
                        var expected = entries.First(other => other.Key is YamlValue otherKey && otherKey.Value == key.Value).Value;
                        FuzzAssert.True(mapping.ContainsKey(key.Value), $"The key {FuzzAssert.Format(key.Value)} is not found by its text");
                        FuzzAssert.True(ReferenceEquals(expected, mapping[key.Value]), $"The key {FuzzAssert.Format(key.Value)} does not find the value of the first key with its text");
                    }

                    AssertStringLookups(entry.Key, visited);
                    AssertStringLookups(entry.Value, visited);
                }

                break;

            case YamlSequence sequence:
                foreach (var item in sequence)
                {
                    AssertStringLookups(item, visited);
                }

                break;
        }
    }

    /// <summary>
    /// <see cref="YamlSerializerOptions.SourceName"/> only adds the name in front of the message of an error: the type of
    /// the exception and its position are the same, and the position appears once in the message.
    /// </summary>
    private static void CheckSourceName(string yaml, YamlSerializerOptions options)
    {
        const string SourceName = "fuzz.yaml";
        var expected = CaptureException(() => YamlSerializer.Deserialize<object>(yaml, options));
        var actual = CaptureException(() => YamlSerializer.Deserialize<object>(yaml, options with { SourceName = SourceName }));
        if (expected is null || actual is null)
            throw new FuzzAssertionException($"Setting SourceName changes whether the input is valid: {expected?.Message} / {actual?.Message}");

        FuzzAssert.Equal(expected.GetType().FullName, actual.GetType().FullName, "Setting SourceName changes the type of the exception");
        FuzzAssert.Equal(SourceName, actual.SourceName, "The exception does not report the source name");
        FuzzAssert.Equal(expected.Start.ToString(), actual.Start.ToString(), "Setting SourceName changes the start of the error");
        FuzzAssert.Equal(expected.End.ToString(), actual.End.ToString(), "Setting SourceName changes the end of the error");
        if (expected.Message.StartsWith($"({expected.Start}) - ({expected.End}): ", StringComparison.Ordinal))
        {
            FuzzAssert.Equal($"{SourceName}: {expected.Message}", actual.Message, "Setting SourceName changes the message of the error");
        }

        static YamlException? CaptureException(Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (YamlException ex)
            {
                return ex;
            }
        }
    }

    [FuzzTarget("yaml-deserialize")]
    [FuzzSeedSource(nameof(GetDeserializeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Deserialize(byte optionsByte1, byte optionsByte2, ReadOnlySpan<byte> data)
    {
        var options = CreateSerializerOptions(optionsByte1, optionsByte2);
        var yaml = FuzzText.Decode(data);

        var fromString = Capture(() => YamlSerializer.Deserialize<object>(yaml, options));
        AssertSameResult(fromString, Capture(() => YamlSerializer.Deserialize<object>(new StringReader(yaml), options)), "The string and TextReader overloads disagree");

        var succeeded = YamlSerializer.TryDeserialize<object>(yaml, out var tried, options);
        FuzzAssert.Equal(fromString.Error is null, succeeded, $"TryDeserialize returns {succeeded} while Deserialize reports {fromString.Error ?? "no error"}");
        AssertSameResult(fromString, new DeserializeResult(tried, fromString.Error), "TryDeserialize and Deserialize disagree");

        // The UTF-8 overloads see the raw bytes, invalid sequences included
        var bytes = data.ToArray();
        using (var utf8Stream = new MemoryStream(bytes))
        {
            var fromStream = Capture(() => YamlSerializer.Deserialize<object>(utf8Stream, options));
            if (Utf8.IsValid(data))
            {
                // A stream does not count its byte order mark as a character, which shifts the character offsets of the errors
                var expected = yaml is ['\uFEFF', ..] ? Capture(() => YamlSerializer.Deserialize<object>(yaml[1..], options)) : fromString;
                AssertSameResult(expected, fromStream, "The string and Stream overloads disagree");
                AssertSameResult(fromString, Capture(() => YamlSerializer.Deserialize<object>(bytes.AsSpan(), options)), "The string and UTF-8 bytes overloads disagree");

                // The same text in UTF-16 reads like in UTF-8, the characters cut between the reads of the stream included.
                // A NUL after the UTF-16 little-endian byte order mark makes it the UTF-32 one.
                if (yaml is not ['\uFEFF' or '\0', ..])
                {
                    byte[] utf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(yaml)];
                    AssertSameResult(fromStream, Capture(() => YamlSerializer.Deserialize<object>(new TrickleStream(utf16), options)), "The UTF-8 and UTF-16 streams disagree");
                }
            }

            // A stream that returns a few bytes per read makes the reader continue in a new buffer at every position
            AssertSameResult(fromStream, Capture(() => YamlSerializer.Deserialize<object>(new TrickleStream(bytes), options)), "A stream read by a few bytes gives another result");

            // The asynchronous overload reads the stream to its end, then reads the same value
            AssertSameResult(fromStream, Capture(() => YamlSerializer.DeserializeAsync<object>(new MemoryStream(bytes), options).AsTask().GetAwaiter().GetResult()), "The Stream and asynchronous overloads disagree");

            // The bytes after a UTF-16 or UTF-32 byte order mark are decoded strictly: an invalid sequence, such as an
            // unpaired surrogate, is reported instead of being replaced with U+FFFD
            foreach (var (preamble, encoding) in (ReadOnlySpan<(byte[], Encoding)>)[([0xFF, 0xFE], Utf16Strict), ([0xFE, 0xFF], Utf16BigEndianStrict), ([0xFF, 0xFE, 0, 0], Utf32Strict)])
            {
                var encoded = Capture(() => YamlSerializer.Deserialize<object>(new MemoryStream([.. preamble, .. bytes]), options));
                if (encoded.Error is null && !IsValidEncoding(encoding, bytes))
                    throw new FuzzAssertionException($"An invalid {encoding.WebName} sequence is not reported");
            }
        }

        _ = YamlSerializer.TryDeserialize<Dictionary<string, object?>>(yaml, out _, options);

        if (fromString.Error is not null)
        {
            CheckSourceName(yaml, options);
            return;
        }

        // ReferenceHandling.Preserve writes an anchor on every collection, which AllowAnchors would reject
        string serialized;
        try
        {
            serialized = YamlSerializer.Serialize(fromString.Value, options);
        }
        catch (YamlException ex) when (!options.ScalarStylePreferences.PreferQuotedForAmbiguousScalars && ex.Message.Contains("same YAML key", StringComparison.Ordinal))
        {
            // Without PreferQuotedForAmbiguousScalars, two keys that differ by their type, such as "23" and 23, are written alike
            return;
        }

        CheckArray(yaml, fromString.Value, options);

        // The UTF-8 overloads write the UTF-8 bytes of the text, and report a lone surrogate, which UTF-8 cannot encode
        AssertSameUtf8(serialized, () => YamlSerializer.SerializeToUtf8Bytes(fromString.Value, options), "SerializeToUtf8Bytes");
        AssertSameUtf8(serialized, () =>
        {
            using var stream = new MemoryStream();
            YamlSerializer.Serialize(stream, fromString.Value, options);
            return stream.ToArray();
        }, "The Stream overload");
        AssertSameUtf8(serialized, () =>
        {
            using var stream = new MemoryStream();
            YamlSerializer.SerializeAsync(stream, fromString.Value, options).GetAwaiter().GetResult();
            return stream.ToArray();
        }, "The asynchronous Stream overload");

        var reloadOptions = options with { AllowAnchors = true, AllowAliases = true };

        object? reloaded;
        try
        {
            reloaded = YamlSerializer.Deserialize<object>(serialized, reloadOptions);
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The serialized value cannot be deserialized: {FuzzAssert.Format(serialized)}", ex);
        }

        // Without PreferQuotedForAmbiguousScalars, a string that reads as another type, such as "1", is written plain.
        // The failsafe schema has no null: the null read from an empty stream is written as "null", a string there.
        if (options.ScalarStylePreferences.PreferQuotedForAmbiguousScalars && !(fromString.Value is null && options is { UseSchema: true, Schema: YamlSchemaKind.Failsafe }))
        {
            FuzzAssert.True(StructuralEquals(fromString.Value, reloaded, new(ReferenceEqualityComparer.Instance)), $"The serialized value deserializes to a different value: {FuzzAssert.Format(serialized)} {Describe(fromString.Value)} != {Describe(reloaded)}");
        }
    }

    // A sequence reads into an array and a queue with the items of the list it reads into. An anchored array, which its items
    // can refer to, is written and read back.
    private static void CheckArray(string yaml, object? value, YamlSerializerOptions options)
    {
        if (value is not List<object?> list)
            return;

        var array = YamlSerializer.Deserialize<object?[]>(yaml, options)!;
        var queue = YamlSerializer.Deserialize<Queue<object?>>(yaml, options)!;
        FuzzAssert.Equal(list.Count, array.Length, "The array and the list have different lengths");
        FuzzAssert.Equal(list.Count, queue.Count, "The queue and the list have different lengths");

        // An alias to the root is the array or the queue itself
        var index = 0;
        foreach (var item in queue)
        {
            FuzzAssert.Equal(ReferenceEquals(list[index], list), ReferenceEquals(array[index], array), "An item is the list, but not the array");
            FuzzAssert.Equal(ReferenceEquals(list[index], list), ReferenceEquals(item, queue), "An item is the list, but not the queue");
            if (list[index] is not (List<object?> or Dictionary<object, object?>))
            {
                FuzzAssert.True(Equals(list[index], array[index]), "The array and the list have different items");
                FuzzAssert.True(Equals(list[index], item), "The queue and the list have different items");
            }

            index++;
        }

        if (options.ReferenceHandling is YamlReferenceHandling.None)
            return;

        var serialized = YamlSerializer.Serialize(array, options);
        try
        {
            var reloaded = YamlSerializer.Deserialize<object?[]>(serialized, options with { AllowAnchors = true, AllowAliases = true })!;
            FuzzAssert.Equal(array.Length, reloaded.Length, "The array that is read back has another length");
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The serialized array cannot be deserialized: {FuzzAssert.Format(serialized)}", ex);
        }
    }

    private static void AssertSameUtf8(string text, Func<byte[]> serialize, string name)
    {
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        byte[]? expected;
        try
        {
            expected = strictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            expected = null;
        }

        byte[]? actual;
        try
        {
            actual = serialize();
        }
        catch (EncoderFallbackException)
        {
            actual = null;
        }

        FuzzAssert.Equal(expected is null, actual is null, $"{name} and the encoding of the text disagree on whether it is valid: {FuzzAssert.Format(text)}");
        FuzzAssert.True(expected is null || expected.AsSpan().SequenceEqual(actual), $"{name} does not write the UTF-8 bytes of the text: {FuzzAssert.Format(text)}");
    }

    /// <summary>
    /// The first byte selects the reading options, the second one the writing options. Zero selects the default options,
    /// so the seeds of the other targets prefixed by two zero bytes exercise the default paths.
    /// </summary>
    private static YamlSerializerOptions CreateSerializerOptions(byte read, byte write)
    {
        return LoadOptions with
        {
            Schema = (YamlSchemaKind)(read & 0b11),
            UseSchema = (read & 0b100) is not 0,
            DuplicateKeyHandling = (YamlDuplicateKeyHandling)(((read >> 3) & 0b11) % 3),
            AllowAnchors = (read & 0b10_0000) is 0,
            AllowAliases = (read & 0b100_0000) is 0,
            ReferenceHandling = (YamlReferenceHandling)(((read >> 7) | ((write >> 6) & 0b10)) % 3),
            WriteIndented = (write & 0b1) is 0,
            IndentBlockSequences = (write & 0b10) is 0,
            ScalarStylePreferences = new YamlScalarStylePreferences
            {
                PreferPlainStyle = (write & 0b100) is 0,
                PreferQuotedForAmbiguousScalars = (write & 0b1000) is 0,
                StringStyle = (ScalarStyle)(((write >> 4) & 0b111) % 6),
            },
        };
    }

    // Whether the bytes are a complete sequence of the encoding, without an unpaired surrogate nor a truncated code unit
    private static bool IsValidEncoding(Encoding encoding, byte[] bytes)
    {
        try
        {
            _ = encoding.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static DeserializeResult Capture(Func<object?> deserialize)
    {
        try
        {
            return new DeserializeResult(deserialize(), Error: null);
        }
        catch (YamlException ex)
        {
            return new DeserializeResult(Value: null, ex.Message);
        }
    }

    private static void AssertSameResult(DeserializeResult expected, DeserializeResult actual, string message)
    {
        FuzzAssert.Equal(expected.Error, actual.Error, message);
        FuzzAssert.True(StructuralEquals(expected.Value, actual.Value, new(ReferenceEqualityComparer.Instance)), $"{message}: {Describe(expected.Value)} != {Describe(actual.Value)}");
    }

    /// <summary>
    /// Compares two values read as <see cref="object"/>: mappings, sequences, and scalars. With ReferenceHandling, an
    /// alias shares the anchored value, possibly in a cycle: the comparison maps each container of one graph to a
    /// container of the other, so both graphs must have the same shape.
    /// </summary>
    private static bool StructuralEquals(object? left, object? right, Dictionary<object, object> visited)
    {
        switch (left, right)
        {
            case (null, null):
                return true;

            case (Dictionary<object, object?> or List<object?>, Dictionary<object, object?> or List<object?>):
                if (visited.TryGetValue(left, out var mapped))
                    return ReferenceEquals(mapped, right);

                visited.Add(left, right);
                return (left, right) switch
                {
                    (List<object?> leftList, List<object?> rightList) => leftList.Count == rightList.Count && leftList.Zip(rightList).All(item => StructuralEquals(item.First, item.Second, visited)),
                    (Dictionary<object, object?> leftDictionary, Dictionary<object, object?> rightDictionary) => leftDictionary.Count == rightDictionary.Count && leftDictionary.All(item => rightDictionary.TryGetValue(item.Key, out var value) && StructuralEquals(item.Value, value, visited)),
                    _ => false,
                };

            case (byte[] leftBytes, byte[] rightBytes):
                return leftBytes.AsSpan().SequenceEqual(rightBytes);

            case (not null, not null):
                return left.GetType() == right.GetType() && left.Equals(right);

            default:
                return false;
        }
    }

    private static string Describe(object? value)
    {
        var builder = new StringBuilder();
        Append(value, new HashSet<object>(ReferenceEqualityComparer.Instance));
        return builder.ToString();

        void Append(object? value, HashSet<object> path)
        {
            switch (value)
            {
                case null:
                    builder.Append("null");
                    break;

                case Dictionary<object, object?> or List<object?> when !path.Add(value):
                    builder.Append("<cycle>");
                    break;

                case List<object?> list:
                    builder.Append('[');
                    foreach (var item in list)
                    {
                        Append(item, path);
                        builder.Append(", ");
                    }

                    builder.Append(']');
                    path.Remove(value);
                    break;

                case Dictionary<object, object?> dictionary:
                    builder.Append('{');
                    foreach (var item in dictionary)
                    {
                        Append(item.Key, path);
                        builder.Append(": ");
                        Append(item.Value, path);
                        builder.Append(", ");
                    }

                    builder.Append('}');
                    path.Remove(value);
                    break;

                default:
                    builder.Append(CultureInfo.InvariantCulture, $"({value.GetType().Name}){FuzzAssert.Format(value)}");
                    break;
            }
        }
    }

    [FuzzTarget("yaml-emitter")]
    [FuzzSeedSource(nameof(GetEmitterSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void EmitterRoundTrip(byte flags, string yaml)
    {
        List<ParsingEvent> events;
        try
        {
            events = ParseEvents(yaml);
        }
        catch (YamlException)
        {
            return;
        }

        var isCanonical = (flags & 0b1) is not 0;
        var forceIndentLess = (flags & 0b10) is not 0;
        var emitKeyQuoted = (flags & 0b100) is not 0;
        var bestIndent = 2 + ((flags >> 3) & 0b111);
        var bestWidth = (flags & 0b100_0000) is 0 ? int.MaxValue : (bestIndent * 2) + 1 + (flags >> 7);

        string emitted;
        using (var writer = new StringWriter { NewLine = "\n" })
        {
            var emitter = new Emitter(writer, bestIndent, bestWidth, isCanonical, forceIndentLess, emitKeyQuoted);
            foreach (var @event in events)
            {
                emitter.Emit(@event);
            }

            emitted = writer.ToString();

            // The scalars written as they are have the text of the scalars written a character at a time
            using (var everyCharacterWriter = new StringWriter { NewLine = "\n" })
            {
                var everyCharacterEmitter = new Emitter(everyCharacterWriter, bestIndent, bestWidth, isCanonical, forceIndentLess, emitKeyQuoted) { WritesEveryCharacter = true };
                foreach (var @event in events)
                {
                    everyCharacterEmitter.Emit(@event);
                }

                FuzzAssert.Equal(everyCharacterWriter.ToString(), emitted, "The scalars written as they are differ from the scalars written a character at a time");
            }

            // The styles of a simple scalar are found without reading its characters one by one: they are the same
            var analyzer = new Emitter(new StringWriter());
            foreach (var scalar in events.OfType<Scalar>())
            {
                FuzzAssert.Equal(analyzer.AnalyzeScalarForTests(scalar.Value, analyzesEveryCharacter: true), analyzer.AnalyzeScalarForTests(scalar.Value, analyzesEveryCharacter: false), $"The styles of the scalar {FuzzAssert.Format(scalar.Value)} differ from the analysis of its characters");
            }
        }

        List<ParsingEvent> reparsed;
        try
        {
            reparsed = ParseEvents(emitted);
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The emitted YAML cannot be parsed: {FuzzAssert.Format(emitted)}", ex);
        }

        FuzzAssert.Equal(DescribeEvents(events, isCanonical, emitKeyQuoted), DescribeEvents(reparsed, isCanonical, emitKeyQuoted), $"The emitted YAML parses to different events: {FuzzAssert.Format(emitted)}");
    }

    private static List<ParsingEvent> ParseEvents(string yaml)
    {
        var events = new List<ParsingEvent>();
        var parser = Yaml.Parser.CreateParser(new StringReader(yaml));
        while (parser.MoveNext())
        {
            events.Add(parser.Current!);
        }

        return events;
    }

    /// <summary>
    /// The emitter quotes a plain scalar it cannot write plain, such as a multi-line one or one starting with an
    /// indicator, which only keeps its meaning when it resolves to a string. The empty plain scalar, a null, stays plain:
    /// as a key, the emitter writes it as an explicit key. The canonical form double-quotes every scalar, as
    /// emitKeyQuoted does for the keys, and the events of the parser hold no resolved tag the emitter could write instead.
    /// </summary>
    private static string ResolveTag(Scalar scalar, bool isQuoted)
    {
        if (isQuoted)
            return "untagged";

        return Schemas.CoreSchema.Instance.TryParse(scalar, decodeValue: false, out var tag, out _) ? tag : "?";
    }

    /// <summary>
    /// The emitter reads a tag that starts with a named handle whose prefix is global, such as "!!str", as a shorthand,
    /// so that a node can be given the tag "!!str" instead of "tag:yaml.org,2002:str". The parser resolves every tag,
    /// but a verbatim local tag, such as <c>!&lt;!!a&gt;</c>, looks like a shorthand: it is expanded the same way here,
    /// unless a %TAG prefix that is a local tag produces it.
    /// </summary>
    private static string? NormalizeTag(string? tag, TagDirective[] directives)
    {
        if (tag is not ['!', ..] || directives.Any(directive => directive.Prefix is ['!', _, ..] && tag.Length > directive.Prefix.Length && tag.StartsWith(directive.Prefix, StringComparison.Ordinal)))
            return tag;

        var shorthand = directives.FirstOrDefault(directive => directive.Handle.Length > 1 && directive.Prefix is [not '!', ..] && tag.Length > directive.Handle.Length && tag.StartsWith(directive.Handle, StringComparison.Ordinal));
        return shorthand is null ? tag : string.Concat(shorthand.Prefix, tag.AsSpan(shorthand.Handle.Length));
    }

    /// <summary>
    /// Describes the semantic part of the events. The presentation may change (scalar and collection styles, document
    /// markers, directives, positions), but not the nodes, their anchors and tags, and the tag an untagged scalar
    /// resolves to.
    /// </summary>
    private static string DescribeEvents(List<ParsingEvent> events, bool isCanonical, bool emitKeyQuoted)
    {
        var builder = new StringBuilder();

        // The number of nodes read in each open collection, negated for a mapping: an even count in a mapping is a key
        var collections = new Stack<int>();
        var directives = DefaultTagDirectives;
        foreach (var @event in events)
        {
            if (@event is DocumentStart documentStart)
            {
                TagDirective[] documentDirectives = [.. documentStart.Tags ?? Enumerable.Empty<TagDirective>()];
                directives = [.. documentDirectives, .. DefaultTagDirectives.Where(directive => !documentDirectives.Any(item => item.Handle == directive.Handle))];
            }

            var isKey = collections.TryPeek(out var count) && count <= 0 && count % 2 is 0;
            if (@event is NodeEvent or AnchorAlias && collections.Count > 0)
            {
                collections.Push(collections.Pop() + (count <= 0 ? -1 : 1));
            }

            switch (@event)
            {
                case SequenceStart:
                    collections.Push(1);
                    break;
                case MappingStart:
                    collections.Push(0);
                    break;
                case SequenceEnd or MappingEnd:
                    collections.Pop();
                    break;
            }

            var description = @event switch
            {
                Scalar scalar => $"=VAL &{scalar.Anchor} <{NormalizeTag(scalar.Tag, directives) ?? ResolveTag(scalar, isCanonical || (emitKeyQuoted && isKey))}> {scalar.Value}",
                SequenceStart sequence => $"+SEQ &{sequence.Anchor} <{NormalizeTag(sequence.Tag, directives)}>",
                MappingStart mapping => $"+MAP &{mapping.Anchor} <{NormalizeTag(mapping.Tag, directives)}>",
                AnchorAlias alias => $"=ALI *{alias.Value}",
                SequenceEnd => "-SEQ",
                MappingEnd => "-MAP",
                DocumentStart => "+DOC",
                DocumentEnd => "-DOC",
                StreamStart => "+STR",
                StreamEnd => "-STR",
                _ => @event.GetType().Name,
            };

            builder.Append(description).Append('\n');
        }

        return builder.ToString();
    }

    private static string Save(YamlStream stream)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        stream.WriteTo(writer);
        return writer.ToString();
    }

    private static ParserResult ReadEvents(IParser parser)
    {
        var events = new List<string>();
        try
        {
            while (parser.MoveNext())
            {
                var current = parser.Current!;
                events.Add($"{current} [{FormatMark(current.Start)}..{FormatMark(current.End)}]");
            }
        }
        catch (YamlException ex)
        {
            FuzzAssert.True(ex.Start.Index >= 0 && ex.End.Index >= ex.Start.Index, $"Invalid error location {ex.Start}..{ex.End}: {ex.Message}");
            return new ParserResult(string.Join('\n', events), ex.Message);
        }

        return new ParserResult(string.Join('\n', events), Error: null);
    }

    private static string FormatMark(Mark mark) => string.Create(CultureInfo.InvariantCulture, $"{mark.Index}:{mark.Line}:{mark.Column}");

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        foreach (var (id, yaml) in GetSuiteCases())
        {
            yield return FuzzSeed.FromText(id, yaml);
        }

        foreach (var (id, yaml) in ReaderEdgeCases)
        {
            yield return FuzzSeed.FromText(id, yaml);
        }
    }

    // The keys and the values that Utf8YamlReader reads on their line without its general path, and the cases that it
    // leaves to the general path: comments, continuation lines, keys after a "-", quoted values followed by a ':'
    private static readonly (string Id, string Yaml)[] ReaderEdgeCases =
    [
        ("null-items", "- a\n-\n- ''\n- [&a , !!str ]\n- {k: , ? : v}\n"),
        ("aliases-in-nested-collections", "- &a [[[x]]]\n- &b [[[*a]]]\n- {k: [*b]}\n"),
        ("characters-that-are-not-ascii", "\u043A\u043B\u044E\u0447: \u00E9 \u20AC \U0001F680\nblock: |\n  \u65E5\u672C\n"),
        ("single-line-scalars", "a: b\nc:   d  \ne: f # g\nh: http://x:80/y\n- i\n"),
        ("long-line", "[" + string.Join(',', Enumerable.Repeat("aé€😀", 200)) + "]"),
        ("flow-collection-keys-on-one-line", "[[a]: b, {c: d}: e, [f, [g]]: h, &x [i]: j, !!seq [k]: l]\n"),
        ("long-flow-collection-key", "[" + string.Join(", ", Enumerable.Repeat("abcdefgh", 100)) + "]: v\n"),
        ("long-explicit-flow-collection-key", "? [" + string.Join(", ", Enumerable.Repeat("abcdefgh", 110)) + "]\n: v\n? {" + string.Join(", ", Enumerable.Range(0, 110).Select(i => $"key{i}: v")) + "}\n: [? [" + string.Join(",", Enumerable.Repeat("abcdefgh", 120)) + "] : v]\n"),
        ("too-long-flow-collection-key", "- [" + string.Join(", ", Enumerable.Repeat("abcdefgh", 110)) + "]: v\n- [[" + new string('k', 1023) + "]: v]\n"),
        ("flow-collection-keys-of-the-maximum-length", "- [[" + new string('k', 1022) + "]: v]\n- [[" + new string('\u00E9', 1022) + "]: v]\n"),
        ("quoted-flow-collection-key-of-the-maximum-length", "- [['" + new string('\u20AC', 1019) + "'] : v]\n"),
        ("tagged-flow-collection-key-of-the-maximum-length", "- [[!<" + new string('t', 1000) + "> k]: v]\n"),
        ("nested-long-flow-sequences", string.Concat(Enumerable.Repeat("[[a, " + new string('\u00E9', 150) + "], ", 10)) + new string(']', 10) + "\n"),
        ("values-ending-with-spaces", "a: x\u00A0\nb: \u3000\n\u00A0c: \"\\u2028\"\nd: |+\n  x\n\n\n"),
        ("tag-directives", string.Concat(Enumerable.Range(0, 20).Select(i => $"%TAG !h{i}! tag:example.com,{i}:\n")) + "---\n- !h0!a x\n- !h19!b y\n- !h0!a z\n...\n%TAG !h0! tag:example.org:\n--- !h0!a x\n"),
        ("long-tag", "%TAG !e! tag:" + new string('a', 1000) + "\n---\n- !e!abcdefghijk x\n- !e!abcdefghijkl x\n"),
        ("core-schema-scalars", "[0x1F, 0o17, -12, +.5, 1., 1e5, -.inf, .nan, NaN, Infinity, 1_000, 0x8000000000000000, 0x20000000000001000, !!str 1, !!int 1, !!int 1.5, !!float 1, !!bool true, !!str true, ! 2, '3']\n"),
        ("long-tokens-before-document-markers", "|\n" + string.Concat(Enumerable.Repeat("  0123456789\n", 60)) + "...\n---\n\"" + string.Concat(Enumerable.Repeat("0123456789\n  ", 60)) + "\"\n--- [\n" + string.Concat(Enumerable.Repeat("a,\n", 200)) + "]\n"),
        ("aliases-of-nested-anchors", "- &a [x, &b {k: &c [y, *a]}, *b]\n- [*c]\n- [*b, *c]\n"),
        ("nested-anchor-redefinition", "outer: &x [ &x inner ]\nafter: *x\nother: &x { &x key: &x value }\nlast: *x\n"),
        ("anchors-of-two-documents", "- &a first\n- *a\n---\n- &a second\n- *a\n"),
        ("aliases-of-long-scalars", "- &a " + new string('1', 600) + "\n- *a\n- [*a, {k: *a}]\n- &b [*a, *a]\n- *b\n"),
        ("aliases-of-a-very-long-scalar", "- &a " + new string('x', 2_500) + "\n- [" + string.Concat(Enumerable.Repeat("*a,", 400)) + "]\n"),
        ("recursive-aliases", "&a [*a, &b {k: *b, l: [*a]}]"),
        ("anchored-arrays", "&a [1, &b [2, 3, &c []], *b, {k: &d [*c]}, *a]"),
        ("mapping-of-nine-keys", "{a: 1, b: 2, c: 3, d: 4, e: 5, f: 6, g: 7, h: 8, i: 9}"),
        ("single-line-scalars-continued", "a: b\n  c\n\n  d\ne: f\n\t\ng: h\n"),
        ("sequence-entry-keys", "- a: b\n  c: d\n- e:\n-   f: g\n    h: i\n- j: k: l\n"),
        ("single-quoted-and-flow-values", "a: 'b''c'\nd: 'e': f\ng: [h, i]\nj: {}\n- [k]: l\nm: [n,\n  o]\n"),
        ("block-collections-on-next-line", "a:\n  b: c\n  d:\n  - e\nf:\n- g\nh:   \n  i: j\nk: # l\n  m: n\no:\n\n  p: q\nr:\n  s\n"),
        ("double-quoted-values","a: \"b\"\nc: \"d\\\" e\" # f\ng: \"h\n  i\"\n- \"j\": k\nl: \"m\": n\n"),
    ];

    /// <summary>Each case with the default options, and with options that vary from one case to the next.</summary>
    /// <summary>
    /// Byte 0: the options. Then a document read into members of the complex and floating-point types. A document that is
    /// read must be written, and the written YAML must read back to values that write the same YAML.
    /// </summary>
    [FuzzTarget("yaml-numerics")]
    [FuzzSeedSource(nameof(GetNumericsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(NumericsTokens))]
    internal static void Numerics(byte optionsIndex, ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.Pick(NumericsOptions, optionsIndex);
        var yaml = FuzzText.Decode(data);
        CheckDecimalDigits(data);

        // The integer types read the same forms, and an integer in the range of several types has the same value in all of them
        foreach (var integerOptions in IntegerOptions)
        {
            var hasInt64 = YamlSerializer.TryDeserialize<long>(yaml, out var int64, integerOptions);
            var hasUInt64 = YamlSerializer.TryDeserialize<ulong>(yaml, out var uint64, integerOptions);
            var hasInt128 = YamlSerializer.TryDeserialize<Int128>(yaml, out var int128, integerOptions);
            var hasUInt128 = YamlSerializer.TryDeserialize<UInt128>(yaml, out var uint128, integerOptions);
            var hasBigInteger = YamlSerializer.TryDeserialize<System.Numerics.BigInteger>(yaml, out var bigInteger, integerOptions);
            FuzzAssert.Equal(hasInt64, hasBigInteger && bigInteger >= long.MinValue && bigInteger <= long.MaxValue, "A long and a BigInteger do not read the same integers");
            FuzzAssert.True(!hasUInt64 || (hasBigInteger && bigInteger == uint64), "A ulong and a BigInteger do not read the same integers");
            FuzzAssert.Equal(hasInt128, hasBigInteger && bigInteger >= Int128.MinValue && bigInteger <= Int128.MaxValue, "An Int128 and a BigInteger do not read the same integers");
            FuzzAssert.Equal(hasUInt128, hasBigInteger && bigInteger.Sign >= 0 && bigInteger <= UInt128.MaxValue, "A UInt128 and a BigInteger do not read the same integers");
            FuzzAssert.True(!hasInt64 || bigInteger == int64, "A long and a BigInteger read different values");
            FuzzAssert.True(!hasInt128 || bigInteger == int128, "An Int128 and a BigInteger read different values");
            FuzzAssert.True(!hasUInt128 || bigInteger == uint128, "A UInt128 and a BigInteger read different values");
            CheckFloatingPoint(yaml, hasBigInteger, bigInteger, integerOptions);
            CheckEnum<FuzzByteEnum>(yaml, byte.MinValue, byte.MaxValue, hasBigInteger, bigInteger, integerOptions);
            CheckEnum<FuzzUInt64Enum>(yaml, ulong.MinValue, ulong.MaxValue, hasBigInteger, bigInteger, integerOptions);
            CheckEnum<FuzzInt16Enum>(yaml, short.MinValue, short.MaxValue, hasBigInteger, bigInteger, integerOptions);
        }

        NumericsPayload? payload;
        try
        {
            payload = YamlSerializer.Deserialize<NumericsPayload>(yaml, options);
        }
        catch (YamlException)
        {
            return;
        }

        if (payload is null)
            return;

        var written = YamlSerializer.Serialize(payload, options);
        NumericsPayload? roundTrip;
        try
        {
            roundTrip = YamlSerializer.Deserialize<NumericsPayload>(written, options);
        }
        catch (YamlException ex)
        {
            FuzzAssert.Fail($"The written YAML cannot be read back: {ex.Message}\n{written}");
            return;
        }

        FuzzAssert.Equal(written, YamlSerializer.Serialize(roundTrip, options), "The written values do not read back to the same values");
    }

    // The digits of a number in decimal notation are read without the parsers of the BCL, which must return the same values
    private static void CheckDecimalDigits(ReadOnlySpan<byte> utf8)
    {
        if (YamlScalar.TryParseDoubleDigits(utf8, out var number))
        {
            FuzzAssert.True(double.TryParse(utf8, NumberStyles.Float, CultureInfo.InvariantCulture, out var expected), "The digits of a number that double.Parse does not read are read as a double");
            FuzzAssert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(number), $"The digits {FuzzAssert.Format(Encoding.UTF8.GetString(utf8))} are not read as the double of double.Parse");
        }

        if (YamlScalar.TryParseDecimalDigits(utf8, out var decimalNumber))
        {
            FuzzAssert.True(decimal.TryParse(utf8, NumberStyles.Float, CultureInfo.InvariantCulture, out var expected), "The digits of a number that decimal.Parse does not read are read as a decimal");
            FuzzAssert.Equal(string.Join(',', decimal.GetBits(expected)), string.Join(',', decimal.GetBits(decimalNumber)), $"The digits {FuzzAssert.Format(Encoding.UTF8.GetString(utf8))} are not read as the decimal of decimal.Parse");
        }
    }

    // The floating-point types read the same scalars, whose value is rounded once, and every integer whatever its base
    private static void CheckFloatingPoint(string yaml, bool hasBigInteger, System.Numerics.BigInteger bigInteger, YamlSerializerOptions options)
    {
        var hasDouble = YamlSerializer.TryDeserialize<double>(yaml, out var number, options);
        FuzzAssert.Equal(hasDouble, YamlSerializer.TryDeserialize<float>(yaml, out var single, options), "A float and a double do not read the same numbers");
        FuzzAssert.Equal(hasDouble, YamlSerializer.TryDeserialize<Half>(yaml, out var half, options), "A Half and a double do not read the same numbers");
        FuzzAssert.True(hasDouble || !YamlSerializer.TryDeserialize<decimal>(yaml, out _, options), "A decimal reads a text that a double does not read");
        FuzzAssert.True(!hasBigInteger || hasDouble, "A double does not read an integer");
        if (hasBigInteger)
        {
            var isDecimal = bigInteger >= new System.Numerics.BigInteger(decimal.MinValue) && bigInteger <= new System.Numerics.BigInteger(decimal.MaxValue);
            FuzzAssert.Equal(isDecimal, YamlSerializer.TryDeserialize<decimal>(yaml, out var decimalNumber, options), "A decimal does not read the integers of its range");
            FuzzAssert.True(!isDecimal || bigInteger == new System.Numerics.BigInteger(decimalNumber), "A decimal and a BigInteger read different values");

            // A negative zero is an integer without sign
            var text = bigInteger.ToString(CultureInfo.InvariantCulture);
            FuzzAssert.True(number == double.Parse(text, CultureInfo.InvariantCulture), "A double and a BigInteger read different values");
            FuzzAssert.True(single == float.Parse(text, CultureInfo.InvariantCulture), "A float and a BigInteger read different values");
            FuzzAssert.True(half == Half.Parse(text, CultureInfo.InvariantCulture), "A Half and a BigInteger read different values");
        }
    }

    // A number that an enum reads is in the range of its underlying type, and an enum reads the integers of this range
    private static void CheckEnum<TEnum>(string yaml, System.Numerics.BigInteger min, System.Numerics.BigInteger max, bool hasBigInteger, System.Numerics.BigInteger bigInteger, YamlSerializerOptions options)
        where TEnum : struct, Enum
    {
        var hasEnum = YamlSerializer.TryDeserialize<TEnum>(yaml, out var value, options);
        if (hasBigInteger)
        {
            FuzzAssert.Equal(bigInteger >= min && bigInteger <= max, hasEnum, $"{typeof(TEnum)} does not read the integers of its range");
            FuzzAssert.True(!hasEnum || value.ToString("D") == bigInteger.ToString(CultureInfo.InvariantCulture), $"{typeof(TEnum)} and BigInteger read different values");
        }
    }

    // An enum without members: every value is read from a number
    private enum FuzzByteEnum : byte;

    private enum FuzzInt16Enum : short;

    private enum FuzzUInt64Enum : ulong;

    /// <summary>
    /// The shortcuts of <see cref="Yaml.Serialization.YamlScalar.ResolvesToNonString"/>, which skip the rules of a schema for
    /// most texts, give the result of the rules for every text: the text is a value of another type than a string when a
    /// rule of the schema reads it as such. The shortcuts of the writer, which quotes a string that reads as a boolean, a
    /// number or another value, give the result of the parsers. The writer rejects an unpaired surrogate, with the same error
    /// and the same text before it, whichever way it writes the text.
    /// </summary>
    [FuzzTarget("yaml-scalar-resolution")]
    [FuzzSeedSource(nameof(GetScalarResolutionSeeds))]
    [FuzzDictionary(nameof(ScalarResolutionTokens))]
    internal static void ScalarResolution(string text)
    {
        // YAML cannot represent an unpaired surrogate, which the writer rejects, and it writes every other text
        var expectedError = ContainsUnpairedSurrogate(text) ? "YamlException: A scalar contains an unpaired UTF-16 surrogate." : null;
        var kinds = (YamlSchemaKind[])[YamlSchemaKind.Json, YamlSchemaKind.Core, YamlSchemaKind.Extended];
        for (var i = 0; i < kinds.Length; i++)
        {
            var expected = ResolutionSchemas[i].TryParse(new Scalar(anchor: null, tag: null, text, ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false), decodeValue: false, out var tag, out _) &&
                !string.Equals(tag, Yaml.Schemas.SchemaBase.StrShortTag, StringComparison.Ordinal);
            FuzzAssert.Equal(expected, Yaml.Serialization.YamlScalar.ResolvesToNonString(text, kinds[i]), $"The {kinds[i]} schema reads {FuzzAssert.Format(text)} as {tag}");
            CheckDecodedValues(text, ResolutionSchemas[i], kinds[i]);

            var writer = new Yaml.Serialization.YamlWriter(new StringBuilder(), new YamlSerializerOptions { Schema = kinds[i] });
            var readsAsOtherValue = text.Length > 0 && !Yaml.Serialization.YamlScalar.IsNull(text) &&
                (Yaml.Serialization.YamlScalar.TryParseBool(text, out _) ||
                 Yaml.Serialization.YamlScalar.TryParseInt64(text, out _) ||
                 Yaml.Serialization.YamlScalar.TryParseDouble(text, out _) ||
                 Yaml.Serialization.YamlScalar.TryParseBigInteger(text, out _) ||
                 Yaml.Serialization.YamlScalar.ResolvesToNonString(text, kinds[i]) ||
                 (char.IsAsciiLetter(text[^1]) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)));
            FuzzAssert.Equal(readsAsOtherValue, writer.ReadsAsBooleanOrNumber(text), $"The writer and the parsers disagree on {FuzzAssert.Format(text)} with the {kinds[i]} schema");

            // The shortcut of the writer for keys gives the style of the analysis, and a dictionary key is written as
            // WritePropertyName writes it
            foreach (var writeIndented in (bool[])[true, false])
            {
                var keyOptions = new YamlSerializerOptions { Schema = kinds[i], WriteIndented = writeIndented };
                var keyWriter = new Yaml.Serialization.YamlWriter(new StringBuilder(), keyOptions);
                if (keyWriter.IsUnambiguousPlainKey(text))
                {
                    FuzzAssert.Equal(ScalarStyle.Plain, keyWriter.GetKeyStyle(text, ScalarStyle.Any), $"The key {FuzzAssert.Format(text)} is not plain with the {kinds[i]} schema");
                }

                var dictionaryKey = WriteDictionaryKey(text, keyOptions, writesEveryKeyInFull: true);
                FuzzAssert.Equal(expectedError, dictionaryKey.Error, $"The error of the dictionary key {FuzzAssert.Format(text)} with the {kinds[i]} schema");
                FuzzAssert.Equal(dictionaryKey, WriteDictionaryKey(text, keyOptions, writesEveryKeyInFull: false), $"The dictionary key {FuzzAssert.Format(text)} is written differently with the {kinds[i]} schema");

                var encodedName = WriteEncodedName(text, keyOptions, writesInFull: true);
                FuzzAssert.Equal(expectedError, encodedName.Error, $"The error of the encoded name {FuzzAssert.Format(text)} with the {kinds[i]} schema");
                FuzzAssert.Equal(encodedName, WriteEncodedName(text, keyOptions, writesInFull: false), $"The encoded name {FuzzAssert.Format(text)} is written differently with the {kinds[i]} schema");

                var encodedNameValue = WriteEncodedNameValue(text, keyOptions, writesInFull: true);
                FuzzAssert.Equal(expectedError, encodedNameValue.Error, $"The error of the value {FuzzAssert.Format(text)} of an encoded name with the {kinds[i]} schema");
                FuzzAssert.Equal(encodedNameValue, WriteEncodedNameValue(text, keyOptions, writesInFull: false), $"The value {FuzzAssert.Format(text)} of an encoded name is written differently with the {kinds[i]} schema");
            }
        }

        // The typed overload gives a value of the requested type, which is the untyped value when the type can represent it
        static void CheckDecodedValues(string text, Yaml.Schemas.SchemaBase schema, YamlSchemaKind kind)
        {
            var scalar = new Scalar(anchor: null, tag: null, text, ScalarStyle.Plain, isPlainImplicit: true, isQuotedImplicit: false);
            _ = schema.TryParse(scalar, decodeValue: true, out _, out var untyped);
            if (untyped is DateTime timestamp)
            {
                if (text[^1] is 'Z')
                {
                    FuzzAssert.Equal(DateTimeKind.Utc, timestamp.Kind, $"The kind of the timestamp {FuzzAssert.Format(text)}");
                }

                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                {
                    FuzzAssert.Equal((parsed.Ticks, parsed.Kind), (timestamp.Ticks, timestamp.Kind), $"The value of the timestamp {FuzzAssert.Format(text)}");
                }
            }

            Int128? integer = untyped switch
            {
                int value => value,
                long value => value,
                ulong value => value,
                _ => null,
            };

            foreach (var type in TypedResolutionTypes)
            {
                var message = $"The {kind} schema reads {FuzzAssert.Format(text)} as {type}";
                var isParsed = schema.TryParse(scalar, type, out var typed);
                FuzzAssert.Equal(isParsed, type.IsInstanceOfType(typed), message);

                if (type == typeof(int) || type == typeof(long) || type == typeof(ulong))
                {
                    Int128? expectedInteger = type == typeof(int) ? (integer >= int.MinValue && integer <= int.MaxValue ? integer : null)
                        : type == typeof(long) ? (integer >= long.MinValue && integer <= long.MaxValue ? integer : null)
                        : integer >= 0 ? integer : null;
                    Int128? actualInteger = typed switch
                    {
                        int value => value,
                        long value => value,
                        ulong value => value,
                        _ => null,
                    };
                    FuzzAssert.Equal(expectedInteger, actualInteger, message);
                }
                else if (type.IsInstanceOfType(untyped))
                {
                    FuzzAssert.Equal(untyped, typed, message);
                }
            }
        }

        // The text as an encoded name, and as its string value
        static (string Output, string? Error) WriteEncodedName(string text, YamlSerializerOptions options, bool writesInFull)
        {
            var name = new Yaml.Serialization.YamlEncodedName(text);
            var builder = new StringBuilder();
            var writer = new Yaml.Serialization.YamlWriter(builder, options) { WritesEveryEncodedNameInFull = writesInFull };
            return WriteMapping(builder, writer, w =>
            {
                w.WriteString(name, text);
                w.WritePropertyName(name);
                w.WriteNullValue();
                w.WriteScalar(name, text.Length);
                w.WriteScalar(name, -(long)text.Length);
                w.WriteScalar(name, text.Length % 2 == 0);
            });
        }

        // The text as the string value of a name that is plain whatever the text is: the value of a text that cannot be
        // written is reached
        static (string Output, string? Error) WriteEncodedNameValue(string text, YamlSerializerOptions options, bool writesInFull)
        {
            var name = new Yaml.Serialization.YamlEncodedName("name");
            var builder = new StringBuilder();
            var writer = new Yaml.Serialization.YamlWriter(builder, options) { WritesEveryEncodedNameInFull = writesInFull };
            return WriteMapping(builder, writer, w =>
            {
                w.WriteString(name, text);
                w.WriteString(name, text);
            });
        }

        static (string Output, string? Error) WriteDictionaryKey(string key, YamlSerializerOptions options, bool writesEveryKeyInFull)
        {
            var builder = new StringBuilder();
            var writer = new Yaml.Serialization.YamlWriter(builder, options) { WritesEveryDictionaryKeyInFull = writesEveryKeyInFull };
            return WriteMapping(builder, writer, w =>
            {
                w.WriteDictionaryPropertyName(key);
                w.WriteString("v");
                w.WriteDictionaryPropertyName(key);
                w.WriteNullValue();
            });
        }

        // Writes a mapping in a sequence: what is written, up to the error when there is one, and the error
        static (string Output, string? Error) WriteMapping(StringBuilder builder, Yaml.Serialization.YamlWriter writer, Action<Yaml.Serialization.YamlWriter> writeEntries)
        {
            string? error = null;
            writer.UseBufferedOutput();
            try
            {
                writer.WriteStartSequence();
                writer.WriteStartMapping();
                writeEntries(writer);
                writer.WriteEndMapping();
                writer.WriteEndSequence();
            }
            catch (YamlException ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
            }

            writer.CompleteBufferedOutput();
            return (builder.ToString(), error);
        }

        static bool ContainsUnpairedSurrogate(ReadOnlySpan<char> text)
        {
            while (!text.IsEmpty)
            {
                if (Rune.DecodeFromUtf16(text, out _, out var consumed) is not OperationStatus.Done)
                    return true;

                text = text[consumed..];
            }

            return false;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScalarResolutionSeeds()
    {
        string[] texts =
        [
            "0", "-1", "+1", "007", "1.5", ".5", "1e5", "1E+5", "-.5e3", "0x1F", "0o17", "0b101", "0xZZ", ".inf", "-.INF", ".NaN", "~", "",
            "null", "True", "yes", "off", "1_000", "250m", "768Mi", "--port=8080", "3.18.7", "2001-12-14", "2001-12-14t21:59:43.10-05:00",
            "12:30", "1,000", "0.5%", "name", "a b", "app.kubernetes.io/name", "a: b", "a #b", "a:b", "tier", "a ", "a\tb",
            "\ud83d\ude00", "\ud800", "a\udc00", "a\ud800b", "\ude00\ud83d", "a\u0001", "1.5\0", "1.5 \0", "a\u0085b", "k" + new string('x', 1024), "k" + new string('\t', 512),
            "0b" + new string('1', 65), "-0x10000000000000000", "0x_1_0000_0000_0000_0000", "0o7777777777777777777777777", "0xFFFFFFFFFFFFFFFF",
            "2025-02-03T12:34:56Z", "2001-12-14 21:59:43.10 Z", "2001-12-14t21:59:43Z", "2001-12-14 21:59:43", "2001-12-14T21:59:43+05:00", "2001-12-14 21:59:43 +5",
            "0001-01-01T00:00:00Z", "9999-12-31T23:59:59-05:00", "2025-02-30", "2025-02-28", "5", "-5", "-0", "99999999999", "2147483648", "-2147483649",
            "9223372036854775808", "-9223372036854775808", "18446744073709551615", "18446744073709551616",
        ];

        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText("scalar-" + i.ToString(CultureInfo.InvariantCulture), texts[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumericsSeeds()
    {
        string[] documents =
        [
            "Complex:\n  Real: 1.5\n  Imaginary: -2.0\n",
            "complex: {real: 3, imaginary: 4}\n",
            "Complex: {Real: 3.0, Imaginary: 4.0, Magnitude: 5.0, Phase: 0.93}\n",
            "Complex: {IMAGINARY: 2}\n",
            "Optional: {Real: .nan, Imaginary: -.inf}\n",
            "Optional: null\n",
            "Values:\n  - {Real: 1, Imaginary: 2}\n  - &a {Real: 3, Imaginary: 4}\n  - *a\n",
            "Complex: 1.5\n",
            "Complex: {Real: abc}\n",
            "Ratio: 1_000.5\n",
            "16.011659366084103",
            "4503599627370496.5",
            "9007199254740993",
            "-0.000",
            "505.60",
            ".5",
            "1234567890123456789",
            "42",
            "0x10",
            "0o17",
            "0b101",
            "-0",
            "+5",
            "1_000",
            "!!str 42",
            "!!int '42'",
            "'42'",
            "170141183460469231731687303715884105727",
            "-170141183460469231731687303715884105728",
            "-0x80000000000000000000000000000000",
            "340282366920938463463374607431768211456",
            "0xFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF",
            "9223372036854775808",
            "256",
            "0x100",
            "0xffffffffffffffff",
            "1__0",
            "1_",
            "0_",
            "017",
            "0x_0A_74_AE",
            "0x_",
            "_1",
            "0_x10",
            "1e_2",
            "1_e2",
            "1e29",
            "79228162514264337593543950336",
            "1.000000059604644775390626",
            "1.00048828125000000000001",
            "0x10000010000000001",
            "!!float 1",
            "!!str 0x1",
            "! 1",
            "Wide: 0x10\nUnsigned: 0o10\nBig: 0b1_0\nWideKeys: {0xFF: 1_0}\nTextRatio: 'NaN'\nTextWide: '-1'\nTextBig: '12345678901234567890123'\n",
            "BFloat16: 1.5\nDecimal32: -5.30\nDecimal64: 123.456\nDecimal128: 0.1000000000000000000000000000000001\n",
            "Decimal64: .inf\nDecimal128: 1E+400\nDecimal32: 9.999999E+96\n",
            "ComplexDouble: {Real: 0.5, Imaginary: 0.25}\nComplexHalf: {Real: 1.0, Imaginary: -.inf}\nComplexDecimal: {Real: 1.50, Imaginary: .nan}\n",
        ];

        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText("numerics-" + i.ToString(CultureInfo.InvariantCulture), [(byte)i], documents[i]);
        }
    }

    private sealed class NumericsPayload
    {
        public System.Numerics.Complex Complex { get; set; }

        public System.Numerics.Complex? Optional { get; set; }

        public List<System.Numerics.Complex>? Values { get; set; }

        public Half Ratio { get; set; }

        public Int128 Wide { get; set; }

        public UInt128? Unsigned { get; set; }

        public System.Numerics.BigInteger Big { get; set; }

        public Dictionary<Int128, System.Numerics.BigInteger>? WideKeys { get; set; }

        [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowNamedFloatingPointLiterals)]
        public Half? TextRatio { get; set; }

        [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
        public Int128? TextWide { get; set; }

        [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
        public System.Numerics.BigInteger TextBig { get; set; }
#if NET11_0_OR_GREATER

        public System.Numerics.BFloat16 BFloat16 { get; set; }

        public System.Numerics.Decimal32 Decimal32 { get; set; }

        public System.Numerics.Decimal64? Decimal64 { get; set; }

        public System.Numerics.Decimal128 Decimal128 { get; set; }

        public System.Numerics.Complex<double> ComplexDouble { get; set; }

        public System.Numerics.Complex<Half> ComplexHalf { get; set; }

        public System.Numerics.Complex<System.Numerics.Decimal64>? ComplexDecimal { get; set; }
#endif
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDeserializeSeeds()
    {
        var index = 0;
        foreach (var (id, yaml) in GetSuiteCases())
        {
            yield return FuzzSeed.FromText(id, [0, 0], yaml);
            yield return FuzzSeed.FromText(id + "-options", [(byte)(index * 37), (byte)(index * 101)], yaml);
            index++;
        }

        // With each handling of the duplicate keys, without and with the schema
        foreach (var (id, yaml) in DeserializeEdgeCases)
        {
            for (var handling = 0; handling < 3; handling++)
            {
                yield return FuzzSeed.FromText(id + "-" + handling.ToString(CultureInfo.InvariantCulture), [(byte)(handling << 3), 0], yaml);
                yield return FuzzSeed.FromText(id + "-schema-" + handling.ToString(CultureInfo.InvariantCulture), [(byte)((handling << 3) | 0b100), 0], yaml);
            }
        }
    }

    // The plain scalars that the untyped converter resolves from their bytes, the keys of a mapping that are checked for
    // duplicates with merge keys, and the strings that the writer quotes, or not, without running every parser
    private static readonly (string Id, string Yaml)[] DeserializeEdgeCases =
    [
        ("plain-scalars", "- 0\n- -5\n- +7\n- 007\n- 1234567890123456789\n- 18446744073709551615\n- 1_000\n- _12\n- +_1\n- _x\n- 0x1F\n- .5\n- -.inf\n- true\n- FALSE\n- tru\n- nullx\n- +foo\n- ~x\n- ~\n- Null\n- Infinity\n- 12 monkeys\n- café\n"),
        ("plain-keys", "0: a\n_12: b\ntrue: c\nnullx: d\n+foo: e\n1_000: f\n"),
        ("syntax-error-unterminated-flow", "name: api\nports: [80, 443"),
        ("syntax-error-escape-after-batch", string.Concat(Enumerable.Range(0, 200).Select(i => $"key{i}: value{i}\n")) + "a: \"\\q\""),
        ("semantic-error-version", "%YAML 2.0\n---\na: 1"),
        ("big-integers", "- 18446744073709551616\n- -9223372036854775809\n- 0x10000000000000001\n- -0x10000000000000000\n- 0o2000000000000000000001\n- 0b10000000000000000000000000000000000000000000000000000000000000001\n- 1_8446_7440_7370_9551_617\n- {18446744073709551616: a, 18446744073709551617: b}\n"),
        ("aliases", "base: &x 1\nlist: [*x, *x]\nother: &x 2\nlast: *x\n---\n[&x 3, *x]\n"),
        ("merge-and-duplicate-keys", "a: 1\n<<: {a: 2, b: 3}\nb: 4\n"),
        ("duplicate-keys-around-merge", "a: 1\na: 2\n<<: {a: 9, c: 3}\na: 5\n"),
        ("deep-indentation-and-repeated-keys", "list:\n- name: a\n  child:\n           name: b\n           items:\n                    - name: c\n                      other: d\n- name: e\n  child:\n           name: f\n           items: []\n"),
        ("quoted-strings","- \"1 _\"\n- \"007  __\"\n- \"_12\"\n- \"Infinity\"\n- \"NaN\"\n- \"43532\"\n- \" 12\"\n- \"true \"\n- \"893 tango street\"\n- \"Oankee Yilo\"\n- \"Infinityy\"\n- \"2001-12-14 21:59:43.10 -5\"\n"),
    ];

    /// <summary>
    /// Each case with the default emitter, and with settings that vary from one case to the next. The outputs of the
    /// emitters of the suite (out.yaml and emit.yaml) are inputs too: they are the same data in another presentation.
    /// </summary>
    private static IEnumerable<(string Name, byte[] Data)> GetEmitterSeeds()
    {
        var index = 0;
        foreach (var (id, yaml) in GetSuiteCases().Concat(GetSuiteEmitterOutputs()))
        {
            yield return FuzzSeed.FromText(id, [0], yaml);
            yield return FuzzSeed.FromText(id + "-options", [(byte)(index * 59)], yaml);
            index++;
        }
    }

    private static IEnumerable<(string Id, string Yaml)> GetSuiteEmitterOutputs()
    {
        using var document = FuzzResources.ReadJson(typeof(YamlFuzzTargets).Assembly, "yaml-test-suite.cases.json");
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var id = item.GetProperty("id").GetString()!;
            foreach (var propertyName in new[] { "out", "emit" })
            {
                if (item.TryGetProperty(propertyName, out var value))
                {
                    yield return (id + "-" + propertyName, value.GetString()!);
                }
            }
        }
    }

    private static IEnumerable<(string Id, string Yaml)> GetSuiteCases()
    {
        using var document = FuzzResources.ReadJson(typeof(YamlFuzzTargets).Assembly, "yaml-test-suite.cases.json");
        foreach (var item in document.RootElement.EnumerateArray())
        {
            yield return (item.GetProperty("id").GetString()!, item.GetProperty("yaml").GetString()!);
        }
    }

    private sealed record ParserResult(string Events, string? Error);

    private sealed record DeserializeResult(object? Value, string? Error);

    /// <summary>A read-only stream that returns between 1 and 3 bytes per read.</summary>
    private sealed class LineReader(string text) : TextReader
    {
        private int _position;

        public override int Peek() => _position < text.Length ? text[_position] : -1;

        public override int Read() => _position < text.Length ? text[_position++] : -1;
    }

    private sealed class TrickleStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var length = Math.Min(Math.Min(buffer.Length, 1 + (_position % 3)), data.Length - _position);
            data.AsSpan(_position, length).CopyTo(buffer);
            _position += length;
            return length;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
