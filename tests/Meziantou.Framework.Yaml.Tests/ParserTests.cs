using System.Collections;
using Meziantou.Framework.Yaml.Events;

namespace Meziantou.Framework.Yaml.Tests;

public class ParserTests : ParserTestHelper
{
    public static TheoryData<string, string, string, bool> ConformanceCases()
    {
        var result = new TheoryData<string, string, string, bool>();
        foreach (var testCase in YamlTestSuite.All)
        {
            result.Add(testCase.Id, testCase.Yaml, testCase.Events, testCase.Error);
        }

        return result;
    }

    [Theory]
    [MemberData(nameof(ConformanceCases))]
    public void YamlTestSuite_StringParser(string id, string yaml, string expectedEvents, bool invalid)
    {
        _ = id;
        using var reader = new StringReader(yaml);
        AssertConformance(Parser.CreateParser(reader), expectedEvents, invalid);
    }

    [Theory]
    [MemberData(nameof(ConformanceCases))]
    public void YamlTestSuite_StreamReaderParser(string id, string yaml, string expectedEvents, bool invalid)
    {
        _ = id;

        // A stream that returns a few bytes per read makes the parser refill its buffer at every position of the document
        using var reader = CreateTrickleStreamReader(yaml);
        AssertConformance(Parser.CreateParser(reader), expectedEvents, invalid);
    }

    // The default directives are added to the declared ones of each document, and the declared ones do not carry over
    [Fact]
    public void DocumentStart_Tags_HaveTheDeclaredAndTheDefaultDirectivesOfTheirDocument()
    {
        const string Yaml = "%TAG !e! tag:example.com,2000:\n%TAG !! tag:example.com,2001:\n--- !e!a 1\n---\n2\n...\n%YAML 1.2\n--- 3\n";
        var parser = Parser.CreateParser(new StringReader(Yaml));
        var documents = new List<DocumentStart>();
        while (parser.MoveNext())
        {
            if (parser.Current is DocumentStart documentStart)
            {
                documents.Add(documentStart);
            }
        }

        Assert.HasCount(3, documents);
        Assert.Equal(["!e! => tag:example.com,2000:", "!! => tag:example.com,2001:", "! => !"], documents[0].Tags!.Select(tag => tag.Handle + " => " + tag.Prefix));
        Assert.Equal(["! => !", "!! => tag:yaml.org,2002:"], documents[1].Tags!.Select(tag => tag.Handle + " => " + tag.Prefix));
        Assert.Equal(["! => !", "!! => tag:yaml.org,2002:"], documents[2].Tags!.Select(tag => tag.Handle + " => " + tag.Prefix));
        Assert.NotSame(documents[1].Tags, documents[2].Tags);
        Assert.Null(documents[1].Version);
        Assert.NotNull(documents[2].Version);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamReaderParser_LongDocument_ReportsTheSameEventsAndPositionsAsTheStringParser(bool trickle)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < 400; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"- name: item-{i}-{new string('x', i % 37)}\n");
            builder.Append(CultureInfo.InvariantCulture, $"  {new string(' ', i % 5)}# comment {i}\n");
            builder.Append(CultureInfo.InvariantCulture, $"  quoted: \"{new string('q', i % 23)} \\u263A é\"\n");
            builder.Append(CultureInfo.InvariantCulture, $"  single: '{new string('s', i % 19)}''{i}'\n");
            builder.Append(CultureInfo.InvariantCulture, $"  flow: [f{new string('f', i % 11)}, {{ k: v{i} }}]\n");
            builder.Append(CultureInfo.InvariantCulture, $"  text: |\n    line {i} 😀\n    {new string('t', i % 29)}\n");
        }

        var yaml = builder.ToString();
        using var reader = trickle ? CreateTrickleStreamReader(yaml) : new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(yaml)));

        Assert.Equal(ReadEventsWithPositions(Parser.CreateParser(new StringReader(yaml))), ReadEventsWithPositions(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData("- a\n- b\n\n# comment\n\n--- \n- c\n")]
    [InlineData("|\n  literal\n\n  text\n\n # comment\n")]
    [InlineData("key: value\n\n\n# first comment\n# second comment\n")]
    [InlineData("key:\n  - item\n\n# comment\n")]
    [InlineData("# first\n---\n- a\n\n# second\n\uFEFF---\n- b\n")]
    public void StreamReaderParser_CommentsAfterTheLastNode_ReportTheSamePositionsAsTheStringParser(string yaml)
    {
        // The end of the document and of its collections are at the end of the last node, in bytes that the refills of
        // the buffer drop before reading the comments
        using var reader = CreateTrickleStreamReader(yaml);

        Assert.Equal(ReadEventsWithPositions(Parser.CreateParser(new StringReader(yaml))), ReadEventsWithPositions(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StreamReaderParser_DeepCollections_ReportTheSameEventsAsTheStringParser(bool flow)
    {
        // More than 16 levels: the reader keeps the stack of its collections in an array, which the tokens before an
        // incomplete token change
        var builder = new StringBuilder();
        for (var i = 0; i < 24; i++)
        {
            if (flow)
            {
                builder.Append(CultureInfo.InvariantCulture, $"{new string(' ', i % 3)}[ item{i}, {{ key{i}: value{i} }},\n");
            }
            else
            {
                builder.Append(CultureInfo.InvariantCulture, $"{new string(' ', 4 * i)}key{i}:\n{new string(' ', 4 * i + 2)}- item{i}\n{new string(' ', 4 * i + 2)}-\n");
            }
        }

        builder.Append(flow ? new string(']', 24) + "\n" : new string(' ', 96) + "last\n");
        var yaml = builder.ToString();
        using var reader = CreateTrickleStreamReader(yaml);

        Assert.Equal(ReadEventsWithPositions(Parser.CreateParser(new StringReader(yaml))), ReadEventsWithPositions(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData("\uFEFF\uFEFF, bar\n")]
    [InlineData("\uFEFF\uFEFF\uFEFF{ a\n")]
    [InlineData("\uFEFF\uFEFF%FOO\n--- [\n")]
    public void StreamReaderParser_ErrorAfterByteOrderMarks_ReportsTheSamePositionAsTheStringParser(string yaml)
    {
        // The reader of the next block starts after the byte order marks that it consumed: only the first one of the
        // line is not a column
        var expected = Assert.Throws<SyntaxErrorException>(() => ReadEventsWithPositions(Parser.CreateParser(new StringReader(yaml))));
        using var reader = CreateTrickleStreamReader(yaml);
        var actual = Assert.Throws<SyntaxErrorException>(() => ReadEventsWithPositions(Parser.CreateParser(reader)));

        Assert.Equal(expected.Message, actual.Message);
    }

    public static TheoryData<string> AllYamlTestSuiteIds() => YamlTestSuite.Ids(_ => true);

    // The parser of a stream reads its bytes: the events, their positions and the errors are the ones of the text, read
    // whole from a seekable stream or by blocks from a stream that returns a few bytes per read, with or without a byte
    // order mark, in UTF-8 or UTF-16
    [Theory]
    [MemberData(nameof(AllYamlTestSuiteIds))]
    public void YamlTestSuite_StreamParser_ReadsTheEventsOfTheText(string id)
    {
        var yaml = YamlTestSuite.Get(id).Yaml;
        var expected = ReadEventsOrError(() => Parser.CreateParser(new StringReader(yaml)));
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(yaml);
        Assert.Equal(expected, ReadEventsOrError(() => Parser.CreateParser(new MemoryStream(utf8))));
        Assert.Equal(expected, ReadEventsOrError(() => Parser.CreateParser(new TrickleStream(utf8))));
        Assert.Equal(expected, ReadEventsOrError(() => Parser.CreateParser(new MemoryStream([0xEF, 0xBB, 0xBF, .. utf8]))));
        Assert.Equal(expected, ReadEventsOrError(() => Parser.CreateParser(new MemoryStream([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(yaml)]))));

        static string ReadEventsOrError(Func<IParser> create)
        {
            try
            {
                return ReadEventsWithPositions(create());
            }
            catch (YamlException ex)
            {
                return "error: " + ex.Message;
            }
        }
    }

    [Fact]
    public void StreamParser_InvalidUtf8_ThrowsSyntaxErrorException()
    {
        using var stream = new MemoryStream([.. "key: "u8, 0xC3, 0x28, (byte)'\n']);
        var parser = Parser.CreateParser(stream);
        Assert.Throws<SyntaxErrorException>(() =>
        {
            while (parser.MoveNext())
            {
            }
        });
    }

    [Fact]
    public void StreamParser_DoesNotDisposeTheStream()
    {
        #region Parser_CreateParserFromStream
        using var stream = new MemoryStream("name: first\nitems: [1, 2]\n"u8.ToArray());

        // The bytes are read as they are, without decoding them to characters first
        var parser = Parser.CreateParser(stream);
        var scalars = new List<string>();
        while (parser.MoveNext())
        {
            if (parser.Current is Scalar scalar)
            {
                scalars.Add(scalar.Value);
            }
        }

        Assert.Equal(["name", "first", "items", "1", "2"], scalars);
        #endregion

        Assert.True(stream.CanRead);
    }

    // The parser computes the locations of the tokens of a batch together: they are the ones that the token source computes
    // for each token when they are asked for, also with other line breaks, byte order marks, non-ASCII characters, and a
    // few bytes of the grammar inserted, removed or replaced
    [Theory]
    [MemberData(nameof(AllYamlTestSuiteIds))]
    public void YamlTestSuite_LocationsComputedByBatch_AreTheLocationsOfEachToken(string id)
    {
        var yaml = YamlTestSuite.Get(id).Yaml;

        // The mutations are the same from one run to the next: string.GetHashCode is randomized
        var random = new Random(id.Aggregate(17, (hash, c) => (hash * 31) + c));
        foreach (var variant in GetLocationVariants(yaml))
        {
            AssertLocationsComputedByBatch(variant, trickle: true);
            for (var i = 0; i < 10; i++)
            {
                AssertLocationsComputedByBatch(Mutate(variant, random), trickle: false);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Utf8YamlReaderTests.CorpusDocuments), MemberType = typeof(Utf8YamlReaderTests))]
    public void Corpus_LocationsComputedByBatch_AreTheLocationsOfEachToken(string name)
    {
        foreach (var variant in GetLocationVariants(ReadResource("corpus." + name + ".yaml")))
        {
            AssertLocationsComputedByBatch(variant, trickle: false);
        }
    }

    [Theory]
    [MemberData(nameof(Utf8YamlReaderTests.TestFiles), MemberType = typeof(Utf8YamlReaderTests))]
    public void TestFiles_LocationsComputedByBatch_AreTheLocationsOfEachToken(string name)
    {
        foreach (var variant in GetLocationVariants(ReadResource("Meziantou.Framework.Yaml.Tests.files." + name)))
        {
            AssertLocationsComputedByBatch(variant, trickle: true);
        }
    }

    private static string ReadResource(string nameSuffix)
    {
        var assembly = typeof(ParserTests).Assembly;
        var resourceName = assembly.GetManifestResourceNames().Single(resource => resource.EndsWith(nameSuffix, StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resourceName)!);
        return reader.ReadToEnd();
    }

    private static string[] GetLocationVariants(string yaml) =>
    [
        yaml,
        yaml.Replace("\n", "\r\n", StringComparison.Ordinal),
        yaml.Replace("\n", "\r", StringComparison.Ordinal),
        "\uFEFF" + yaml,
        yaml.Replace(" ", " é", StringComparison.Ordinal).Replace("\n", "\n\uFEFF# \U0001F600 comment\n", StringComparison.Ordinal),
    ];

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static string Mutate(string yaml, Random random)
    {
        const string Alphabet = " \t\n\r:#-?&*!|>'\"%@`,[]{}abc19é\uFEFF";
        var builder = new StringBuilder(yaml);
        var count = random.Next(1, 4);
        for (var i = 0; i < count; i++)
        {
            var position = builder.Length == 0 ? 0 : random.Next(builder.Length);
            switch (random.Next(3))
            {
                case 0:
                    builder.Insert(position, Alphabet[random.Next(Alphabet.Length)]);
                    break;

                case 1 when builder.Length > 0:
                    builder.Remove(position, 1);
                    break;

                case 2 when builder.Length > 0:
                    builder[position] = Alphabet[random.Next(Alphabet.Length)];
                    break;
            }
        }

        return builder.ToString();
    }

    private static void AssertLocationsComputedByBatch(string yaml, bool trickle)
    {
        var expected = ReadTokenLocations(new Utf8YamlTokenSource(yaml, new Utf8YamlReaderOptions(), sourceName: null));
        Assert.Equal(expected, ReadTokenLocations(new Utf8YamlTokenSource(yaml, new Utf8YamlReaderOptions(), sourceName: null, poolsBuffer: true) { ComputesMarksByBatch = true }));
        if (trickle)
        {
            using var reader = CreateTrickleStreamReader(yaml);
            using var expectedReader = CreateTrickleStreamReader(yaml);
            Assert.Equal(ReadTokenLocations(new Utf8YamlTokenSource(expectedReader, new Utf8YamlReaderOptions(), sourceName: null)), ReadTokenLocations(new Utf8YamlTokenSource(reader, new Utf8YamlReaderOptions(), sourceName: null) { ComputesMarksByBatch = true }));
        }
    }

    // The events and their locations, and the error that ends the input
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

    private static StreamReader CreateTrickleStreamReader(string yaml)
    {
        // The byte order mark of the document, if any, is kept as a character, like the string parser sees it
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        return new StreamReader(new TrickleStream(encoding.GetBytes(yaml)), encoding, detectEncodingFromByteOrderMarks: false, bufferSize: 16);
    }

    private static string ReadEventsWithPositions(IParser parser)
    {
        var result = new StringBuilder();
        while (parser.MoveNext())
        {
            var current = parser.Current!;
            result.Append(CultureInfo.InvariantCulture, $"{current} {current.Start.Index}:{current.Start.Line}:{current.Start.Column}..{current.End.Index}:{current.End.Line}:{current.End.Column}\n");
        }

        return result.ToString();
    }

    // An incomplete token was read again after each line, with an exception each time: the work was quadratic
    [Theory]
    [InlineData("[\n", "a,\n", "]\n")]
    [InlineData("k: \"\n", "  text\n", "  \"\n")]
    [InlineData("k: |\n", "  text\n", "l: m\n")]
    [InlineData("k:\n", "  text\n", "l: m\n")]
    [InlineData("", "# comment\n", "a: b\n")]
    public void TokenSource_TextReaderOfManyLines_ReadsTheTokensInFewAttempts(string start, string line, string end)
    {
        const int Count = 5_000;
        var yaml = start + string.Concat(Enumerable.Repeat(line, Count)) + end;
        var expected = ReadTokenLocations(new Utf8YamlTokenSource(yaml, new Utf8YamlReaderOptions(), sourceName: null));

        var exceptionCount = 0;
        var threadId = Environment.CurrentManagedThreadId;
        void OnException(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is YamlException && Environment.CurrentManagedThreadId == threadId)
            {
                exceptionCount++;
            }
        }

        string actual;
        AppDomain.CurrentDomain.FirstChanceException += OnException;
        try
        {
            actual = ReadTokenLocations(new Utf8YamlTokenSource(new LineReader(yaml), new Utf8YamlReaderOptions(), sourceName: null));
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnException;
        }

        Assert.Equal(expected, actual);
        Assert.True(exceptionCount < 100, $"{exceptionCount} exceptions");
    }

    // A document that ends with a marker is available without waiting for the text after it
    [Theory]
    [InlineData("...\n")]
    [InlineData("---\n")]
    [InlineData("...\r\n")]
    [InlineData("... # end\n")]
    [InlineData("...\t# end\r\n")]
    [InlineData("--- next\n")]
    [InlineData("---\tnext\n")]
    [InlineData("\uFEFF---\n")]
    [InlineData("\uFEFF--- next\n")]
    public void TokenSource_LongScalarBeforeADocumentMarker_DoesNotReadMuchFurther(string marker)
    {
        var scalar = "|\n" + string.Concat(Enumerable.Repeat("  0123456789\n", 300));
        var reader = new LineReader(scalar + marker + string.Concat(Enumerable.Repeat("# next\n", 300)));
        var source = new Utf8YamlTokenSource(reader, new Utf8YamlReaderOptions(), sourceName: null);
        while (source.Read() && source.Kind is not Utf8YamlTokenKind.Scalar)
        {
        }

        Assert.Equal(Utf8YamlTokenKind.Scalar, source.Kind);
        Assert.True(reader.Position <= scalar.Length + marker.Length, $"{reader.Position - scalar.Length} characters read after the scalar");
    }

    // A text reader that is not a StringReader, which the parser reads as a string
    private sealed class LineReader(string text) : TextReader
    {
        public int Position { get; private set; }

        public override int Peek() => Position < text.Length ? text[Position] : -1;

        public override int Read() => Position < text.Length ? text[Position++] : -1;
    }

    /// <summary>A read-only stream that returns between 1 and 3 bytes per read, or at most <paramref name="readLength"/> bytes.</summary>
    internal sealed class TrickleStream(byte[] data, int? readLength = null) : Stream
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
            var length = Math.Min(Math.Min(buffer.Length, readLength ?? (1 + (_position % 3))), data.Length - _position);
            data.AsSpan(_position, length).CopyTo(buffer);
            _position += length;
            return length;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public static TheoryData<string> EmitterOutputCases() => YamlTestSuite.Ids(testCase => !testCase.Error && (testCase.Out is not null || testCase.Emit is not null));

    [Theory]
    [MemberData(nameof(EmitterOutputCases))]
    public void YamlTestSuite_EmitterOutputsRepresentTheSameData(string id)
    {
        // out.yaml (a normalizing emitter) and emit.yaml (an emitter that keeps the styles) change the presentation of
        // in.yaml, not its data
        var testCase = YamlTestSuite.Get(id);
        var expected = YamlTestSuite.ReadRepresentation(testCase.Yaml);
        if (testCase.Out is not null)
        {
            Assert.Equal(expected, YamlTestSuite.ReadRepresentation(testCase.Out));
        }

        if (testCase.Emit is not null)
        {
            Assert.Equal(expected, YamlTestSuite.ReadRepresentation(testCase.Emit));
        }
    }

    [Theory]
    [InlineData("\\x0")]
    [InlineData("\\u123")]
    [InlineData("\\U00110000")]
    [InlineData("\\UFFFFFFFF")]
    [InlineData("\\uD800")]
    [InlineData("\\uDC00")]
    [InlineData("\\uD800\\u0041")]
    [InlineData("\\uDC00\\uD800")]
    [InlineData("\\'")]
    public void InvalidUnicodeEscapes_ThrowYamlException(string escape)
    {
        using var reader = new StringReader("\"" + escape + "\"");
        Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData("%C0%AF")]
    [InlineData("%ED%A0%80")]
    [InlineData("%F4%90%80%80")]
    [InlineData("%FF")]
    [InlineData("%E2%82")]
    [InlineData("%GG")]
    public void InvalidTagUtf8Escapes_ThrowYamlException(string escape)
    {
        using var reader = new StringReader("!<tag:example.com," + escape + "> value");
        Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData(0x01)]
    [InlineData(0x0B)]
    [InlineData(0x1F)]
    [InlineData(0x7F)]
    [InlineData(0x9F)]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFF)]
    public void NonPrintableInput_ThrowsYamlException(int codePoint)
    {
        var character = ((char)codePoint).ToString();

        // Quoted scalars accept every non-C0 character (YAML 1.2 §5.1).
        var inputs = codePoint < 0x20 || char.IsSurrogate((char)codePoint)
            ? new[] { "a" + character, "'a" + character + "'", "\"a" + character + "\"", "|\n  a" + character, "# a" + character }
            : new[] { "a" + character, "|\n  a" + character, "# a" + character };
        foreach (var yaml in inputs)
        {
            using var reader = new StringReader(yaml);
            Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
        }
    }

    [Theory]
    [InlineData(0x7F)]
    [InlineData(0x80)]
    [InlineData(0x9F)]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFF)]
    public void NonC0Characters_AreAllowedInQuotedScalars(int codePoint)
    {
        var character = ((char)codePoint).ToString();
        foreach (var (yaml, expected) in new[]
        {
            ("'a" + character + "b'", "+STR\n+DOC\n=VAL 'a" + character + "b\n-DOC\n-STR"),
            ("\"a" + character + "b\"", "+STR\n+DOC\n=VAL \"a" + character + "b\n-DOC\n-STR"),
            ("[\"" + character + "\"]", "+STR\n+DOC\n+SEQ []\n=VAL \"" + character + "\n-SEQ\n-DOC\n-STR"),
        })
        {
            using var reader = new StringReader(yaml);
            Assert.Equal(expected, YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
        }
    }

    [Theory]
    [InlineData("- Invalid use of BOM\n\uFEFF- Inside a document.\n")]
    [InlineData("- a\n\uFEFF- b\n")]
    [InlineData("a: 1\n\uFEFFb: 2\n")]
    [InlineData("---\n\uFEFFa\n")]
    [InlineData("[\n\uFEFFa]\n")]
    [InlineData("a\n\uFEFF...\n")]
    public void ByteOrderMarks_AreRejectedInsideDocuments(string yaml)
    {
        using var reader = new StringReader(yaml);
        Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData("- !<!> foo\n")]
    [InlineData("- !<$:?> bar\n")]
    [InlineData("!<foo> bar\n")]
    [InlineData("!<1a:b> bar\n")]
    public void InvalidVerbatimTags_ThrowYamlException(string yaml)
    {
        using var reader = new StringReader(yaml);
        Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData("!<!bar> baz\n", "+STR\n+DOC\n=VAL <!bar> :baz\n-DOC\n-STR")]
    [InlineData("!<tag:yaml.org,2002:str> foo\n", "+STR\n+DOC\n=VAL <tag:yaml.org,2002:str> :foo\n-DOC\n-STR")]
    [InlineData("!<urn:a.b-c+d:e> foo\n", "+STR\n+DOC\n=VAL <urn:a.b-c+d:e> :foo\n-DOC\n-STR")]
    public void ValidVerbatimTags_AreAccepted(string yaml, string expected)
    {
        using var reader = new StringReader(yaml);
        Assert.Equal(expected, YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData("\uFEFF---\nvalue", "+STR\n+DOC ---\n=VAL :value\n-DOC\n-STR")]
    [InlineData("\uFEFFkey: value", "+STR\n+DOC\n+MAP\n=VAL :key\n=VAL :value\n-MAP\n-DOC\n-STR")]
    [InlineData("first\n...\n\uFEFF---\nsecond", "+STR\n+DOC\n=VAL :first\n-DOC ...\n+DOC ---\n=VAL :second\n-DOC\n-STR")]
    [InlineData("first\n\uFEFF--- second", "+STR\n+DOC\n=VAL :first\n-DOC\n+DOC ---\n=VAL :second\n-DOC\n-STR")]
    [InlineData("- first\n\uFEFF---\nsecond", "+STR\n+DOC\n+SEQ\n=VAL :first\n-SEQ\n-DOC\n+DOC ---\n=VAL :second\n-DOC\n-STR")]
    [InlineData("first\n...\n\uFEFFsecond", "+STR\n+DOC\n=VAL :first\n-DOC ...\n+DOC\n=VAL :second\n-DOC\n-STR")]
    [InlineData("'a\uFEFFb'", "+STR\n+DOC\n=VAL 'a\uFEFFb\n-DOC\n-STR")]
    [InlineData("\"a\uFEFFb\"", "+STR\n+DOC\n=VAL \"a\uFEFFb\n-DOC\n-STR")]
    public void ByteOrderMarks_AreAllowedInDocumentPrefixesAndQuotedScalars(string yaml, string expected)
    {
        using var reader = new StringReader(yaml);
        Assert.Equal(expected, YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData("a\uFEFFb")]
    [InlineData("|\n  a\uFEFFb")]
    [InlineData(">\n  a\uFEFFb")]
    public void ByteOrderMarks_AreRejectedInsideUnquotedScalars(string yaml)
    {
        using var reader = new StringReader(yaml);
        Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData(1023, false)]
    [InlineData(1024, false)]
    [InlineData(1025, false)]
    [InlineData(1023, true)]
    [InlineData(1024, true)]
    [InlineData(1025, true)]
    public void ImplicitKeyLengthLimit_CountsUnicodeCharacters(int length, bool supplementary)
    {
        var key = supplementary ? string.Concat(Enumerable.Repeat("\U0001F600", length)) : new string('a', length);
        var yaml = key + ": value\n";
        using var reader = new StringReader(yaml);
        var parser = Parser.CreateParser(reader);
        if (length > 1024)
        {
            Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(parser));
        }
        else
        {
            Assert.Equal("+STR\n+DOC\n+MAP\n=VAL :" + key + "\n=VAL :value\n-MAP\n-DOC\n-STR", YamlTestSuite.ReadEvents(parser));
        }
    }

    [Theory]
    [InlineData("|\na\n  b\n", "+STR\n+DOC\n=VAL |a\\n  b\\n\n-DOC\n-STR")]
    [InlineData(">\na\n  b\nc\n", "+STR\n+DOC\n=VAL >a\\n  b\\nc\\n\n-DOC\n-STR")]
    [InlineData("--- |\n- >\n x\n", "+STR\n+DOC ---\n=VAL |- >\\n x\\n\n-DOC\n-STR")]
    [InlineData("|\nx\n  ", "+STR\n+DOC\n=VAL |x\\n  \\n\n-DOC\n-STR")]
    [InlineData("|\n\ta\n", "+STR\n+DOC\n=VAL |\\ta\\n\n-DOC\n-STR")]
    [InlineData("a: |+\n  abc", "+STR\n+DOC\n+MAP\n=VAL :a\n=VAL |abc\\n\n-MAP\n-DOC\n-STR")]
    [InlineData(">+\nabc", "+STR\n+DOC\n=VAL >abc\\n\n-DOC\n-STR")]
    [InlineData("strip: >-\n \nclip: x", "+STR\n+DOC\n+MAP\n=VAL :strip\n=VAL >\n=VAL :clip\n=VAL :x\n-MAP\n-DOC\n-STR")]
    [InlineData("? a\n: - b", "+STR\n+DOC\n+MAP\n=VAL :a\n+SEQ\n=VAL :b\n-SEQ\n-MAP\n-DOC\n-STR")]
    [InlineData("? - ? a\n    : b\n: - c", "+STR\n+DOC\n+MAP\n+SEQ\n+MAP\n=VAL :a\n=VAL :b\n-MAP\n-SEQ\n+SEQ\n=VAL :c\n-SEQ\n-MAP\n-DOC\n-STR")]
    [InlineData("- x\n\t#c", "+STR\n+DOC\n+SEQ\n=VAL :x\n-SEQ\n-DOC\n-STR")]
    [InlineData("k: v\n\t# c\n", "+STR\n+DOC\n+MAP\n=VAL :k\n=VAL :v\n-MAP\n-DOC\n-STR")]
    [InlineData("!#a b", "+STR\n+DOC\n=VAL <!#a> :b\n-DOC\n-STR")]
    [InlineData("%TAG !e! tag:x#\n--- !e!a b", "+STR\n+DOC ---\n=VAL <tag:x#a> :b\n-DOC\n-STR")]
    [InlineData("[!]", "+STR\n+DOC\n+SEQ []\n=VAL <!> :\n-SEQ\n-DOC\n-STR")]
    [InlineData("- &a\u0085 b\n- *a\u0085", "+STR\n+DOC\n+SEQ\n=VAL &a\u0085 :b\n=ALI *a\u0085\n-SEQ\n-DOC\n-STR")]
    public void SpecificationEdgeCases_ProduceExpectedEvents(string yaml, string expected)
    {
        using var reader = new StringReader(yaml);
        Assert.Equal(expected, YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    [Theory]
    [InlineData(": - b")]
    [InlineData(": a: b")]
    [InlineData("- : - b")]
    [InlineData("? a\n: b\n: - c")]
    [InlineData("k:\n>\n text")]
    [InlineData("k:\n|\n text")]
    [InlineData("-\n>")]
    [InlineData("a: &b\n>")]
    [InlineData("k:\n\ta")]
    [InlineData("k:\n\t\"a\"")]
    [InlineData("a: &b\n\ta")]
    [InlineData("k: \"a\n\t\n b\"")]
    [InlineData("k: a\n\t\n b")]
    [InlineData("k: \"\\\n\"")]
    [InlineData("- [a\nb]")]
    [InlineData("- { multi\nline: value}")]
    [InlineData("&a[b]")]
    [InlineData("[&a[b]]")]
    [InlineData("[!t{a: b}]")]
    [InlineData("%TAG !a_b! tag:example.org,2026:\n---\n!a_b!value x")]
    [InlineData("--- !a_b!value x")]
    public void SpecificationEdgeCases_ThrowYamlException(string yaml)
    {
        using var reader = new StringReader(yaml);
        Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(Parser.CreateParser(reader)));
    }

    private static void AssertConformance(IParser parser, string expectedEvents, bool invalid)
    {
        if (invalid)
        {
            Assert.ThrowsAny<YamlException>(() => YamlTestSuite.ReadEvents(parser));
        }
        else
        {
            Assert.Equal(expectedEvents, YamlTestSuite.ReadEvents(parser));
            Assert.False(parser.MoveNext());
        }
    }

    [Fact]
    public void EmptyDocument()
    {
        AssertSequenceOfEventsFrom(ParserFor("empty.yaml"),
            StreamStart,
            StreamEnd);
    }

    [Fact]
    public void VerifyEventsOnExample1()
    {
        AssertSequenceOfEventsFrom(ParserFor("test1.yaml"),
            StreamStart,
            DocumentStart(Explicit, Version(1, 1),
                TagDirective("!", "!foo"),
                TagDirective("!yaml!", TagYaml),
                TagDirective("!!", TagYaml)),
            PlainScalar(string.Empty),
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample2()
    {
        AssertSequenceOfEventsFrom(ParserFor("test2.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            SingleQuotedScalar("a scalar"),
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample3()
    {
        AssertSequenceOfEventsFrom(ParserFor("test3.yaml"),
            StreamStart,
            DocumentStart(Explicit),
            SingleQuotedScalar("a scalar"),
            DocumentEnd(Explicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample4()
    {
        AssertSequenceOfEventsFrom(ParserFor("test4.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            SingleQuotedScalar("a scalar"),
            DocumentEnd(Implicit),
            DocumentStart(Explicit),
            SingleQuotedScalar("another scalar"),
            DocumentEnd(Implicit),
            DocumentStart(Explicit),
            SingleQuotedScalar("yet another scalar"),
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample5()
    {
        AssertSequenceOfEventsFrom(ParserFor("test5.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            AnchoredFlowSequenceStart("A"),
            AnchorAlias("A"),
            SequenceEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample6()
    {
        var parser = ParserFor("test6.yaml");
        AssertSequenceOfEventsFrom(parser,
            StreamStart,
            DocumentStart(Implicit),
            ExplicitDoubleQuotedScalar(TagYaml + "float", "3.14"),
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample7()
    {
        AssertSequenceOfEventsFrom(ParserFor("test7.yaml"),
            StreamStart,
            DocumentStart(Explicit),
            PlainScalar(string.Empty),
            DocumentEnd(Implicit),
            DocumentStart(Explicit),
            PlainScalar("a plain scalar"),
            DocumentEnd(Implicit),
            DocumentStart(Explicit),
            SingleQuotedScalar("a single-quoted scalar"),
            DocumentEnd(Implicit),
            DocumentStart(Explicit),
            DoubleQuotedScalar("a double-quoted scalar"),
            DocumentEnd(Implicit),
            DocumentStart(Explicit),
            LiteralScalar("a literal scalar"),
            DocumentEnd(Implicit),
            DocumentStart(Explicit),
            FoldedScalar("a folded scalar"),
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample8()
    {
        AssertSequenceOfEventsFrom(ParserFor("test8.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            FlowSequenceStart,
            PlainScalar("item 1"),
            PlainScalar("item 2"),
            PlainScalar("item 3"),
            SequenceEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample9()
    {
        AssertSequenceOfEventsFrom(ParserFor("test9.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            FlowMappingStart,
            PlainScalar("a simple key"),
            PlainScalar("a value"),
            PlainScalar("a complex key"),
            PlainScalar("another value"),
            MappingEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample10()
    {
        AssertSequenceOfEventsFrom(ParserFor("test10.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            BlockSequenceStart,
            PlainScalar("item 1"),
            PlainScalar("item 2"),
            BlockSequenceStart,
            PlainScalar("item 3.1"),
            PlainScalar("item 3.2"),
            SequenceEnd,
            BlockMappingStart,
            PlainScalar("key 1"),
            PlainScalar("value 1"),
            PlainScalar("key 2"),
            PlainScalar("value 2"),
            MappingEnd,
            SequenceEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample11()
    {
        AssertSequenceOfEventsFrom(ParserFor("test11.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            BlockMappingStart,
            PlainScalar("a simple key"),
            PlainScalar("a value"),
            PlainScalar("a complex key"),
            PlainScalar("another value"),
            PlainScalar("a mapping"),
            BlockMappingStart,
            PlainScalar("key 1"),
            PlainScalar("value 1"),
            PlainScalar("key 2"),
            PlainScalar("value 2"),
            MappingEnd,
            PlainScalar("a sequence"),
            BlockSequenceStart,
            PlainScalar("item 1"),
            PlainScalar("item 2"),
            SequenceEnd,
            MappingEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample12()
    {
        AssertSequenceOfEventsFrom(ParserFor("test12.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            BlockSequenceStart,
            BlockSequenceStart,
            PlainScalar("item 1"),
            PlainScalar("item 2"),
            SequenceEnd,
            BlockMappingStart,
            PlainScalar("key 1"),
            PlainScalar("value 1"),
            PlainScalar("key 2"),
            PlainScalar("value 2"),
            MappingEnd,
            BlockMappingStart,
            PlainScalar("complex key"),
            PlainScalar("complex value"),
            MappingEnd,
            SequenceEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample13()
    {
        AssertSequenceOfEventsFrom(ParserFor("test13.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            BlockMappingStart,
            PlainScalar("a sequence"),
            BlockSequenceStart,
            PlainScalar("item 1"),
            PlainScalar("item 2"),
            SequenceEnd,
            PlainScalar("a mapping"),
            BlockMappingStart,
            PlainScalar("key 1"),
            PlainScalar("value 1"),
            PlainScalar("key 2"),
            PlainScalar("value 2"),
            MappingEnd,
            MappingEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokensOnExample14()
    {
        AssertSequenceOfEventsFrom(ParserFor("test14.yaml"),
            StreamStart,
            DocumentStart(Implicit),
            BlockMappingStart,
            PlainScalar("key"),
            BlockSequenceStart,
            PlainScalar("item 1"),
            PlainScalar("item 2"),
            SequenceEnd,
            MappingEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    [Fact]
    public void VerifyTokenWithLocalTags()
    {
        AssertSequenceOfEventsFrom(ParserFor("local-tags.yaml"),
            StreamStart,
            DocumentStart(Explicit),
            TaggedBlockMappingStart("!MyObject"),
            PlainScalar("a"),
            PlainScalar("1.0"),
            PlainScalar("b"),
            PlainScalar("42"),
            PlainScalar("c"),
            PlainScalar("-7"),
            MappingEnd,
            DocumentEnd(Implicit),
            StreamEnd);
    }

    private static IParser ParserFor(string name)
    {
        return Parser.CreateParser(YamlFile(name));
    }

    private static void AssertSequenceOfEventsFrom(IParser parser, params ParsingEvent[] events)
    {
        var eventNumber = 1;
        foreach (var expected in events)
        {
            Assert.True(parser.MoveNext(), $"Missing parse event number {eventNumber.ToString(CultureInfo.InvariantCulture)}");
            Assert.NotNull(parser.Current, $"Missing parse event number {eventNumber.ToString(CultureInfo.InvariantCulture)}");
            AssertEvent(expected, parser.Current, eventNumber);
            eventNumber++;
        }
        Assert.False(parser.MoveNext(), "Found extra parse events");
    }

    private static void AssertEvent(ParsingEvent expected, ParsingEvent actual, int eventNumber)
    {
        Assert.Equal(expected.GetType(), actual.GetType(), $"Parse event {eventNumber.ToString(CultureInfo.InvariantCulture)} is not of the expected type.");

        foreach (var property in expected.GetType().GetProperties())
        {
            if (property.PropertyType == typeof(Mark) || !property.CanRead)
            {
                continue;
            }

            var value = property.GetValue(actual, null);
            var expectedValue = property.GetValue(expected, null);
            if (expectedValue is IEnumerable enumerable && !(expectedValue is string))
            {
                Dump.Write("\t{0} = {{", property.Name);
                Dump.Write(string.Join(", ", (IEnumerable?)value));
                Dump.WriteLine("}");

                if (expectedValue is ICollection expectedCollection && value is ICollection collection)
                {
                    var expectedCount = expectedCollection.Count;
                    var valueCount = collection.Count;
                    Assert.Equal(expectedCount, valueCount, $"Compared size of collections in property {property.Name} in parse event {eventNumber.ToString(CultureInfo.InvariantCulture)}");
                }

                var values = ((IEnumerable)value!).GetEnumerator();
                var expectedValues = enumerable.GetEnumerator();
                while (expectedValues.MoveNext())
                {
                    Assert.True(values.MoveNext(), $"Property {property.Name} in parse event {eventNumber.ToString(CultureInfo.InvariantCulture)} had too few elements");
                    Assert.Equal(expectedValues.Current, values.Current, $"Compared element in property {property.Name} in parse event {eventNumber.ToString(CultureInfo.InvariantCulture)}");
                }
                Assert.False(values.MoveNext(), $"Property {property.Name} in parse event {eventNumber.ToString(CultureInfo.InvariantCulture)} had too many elements");
            }
            else
            {
                Dump.WriteLine("\t{0} = {1}", property.Name, value);
                Assert.Equal(expectedValue, value, $"Compared property {property.Name} in parse event {eventNumber.ToString(CultureInfo.InvariantCulture)}");
            }
        }
    }
}


