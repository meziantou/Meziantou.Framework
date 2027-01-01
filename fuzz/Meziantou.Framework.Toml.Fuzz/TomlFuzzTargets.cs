using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Serialization;
using Meziantou.Framework.Toml.Text;
using LanguageToml = Meziantou.Framework.Language.Toml;

namespace Meziantou.Framework.Toml.Fuzz;

/// <summary>
/// Malformed TOML must only throw <see cref="TomlException"/>. <see cref="Utf8TomlReader"/> must read the same tokens
/// whatever the size of the blocks it is given, <see cref="TomlDocument"/>, the nodes and the serializer must agree with
/// each other, what they write must read back to the same values, the reflection-based serializer and the source-generated
/// context must read the same typed values, and every pipeline must agree with
/// <c>Meziantou.Framework.Language.Toml</c>, an independent implementation, about which documents are valid.
/// </summary>
public static partial class TomlFuzzTargets
{
    internal static readonly string[] Tokens =
    [
        "=", " = ", "[", "]", "[[", "]]", "{", "}", "{ ", " }", ",", ", ", ".", "\"", "'", "\"\"\"", "'''", "#", " # ", "\\", "\\u00E9", "\\U0001F600", "\\x41", "\\e", "\\n", "\\t", "\\\"", "\\\n",
        "\\b", "\\f", "\\r", "\\\\", "\\u", "\\U", "\\uD800", "\"\"\"\n", "'''\n", "\"\"\"\"", "''''",
        "\n", "\r\n", "\r", "\t", " ", "\uFEFF", "true", "false", "inf", "+inf", "-inf", "nan", "+nan", "-nan", "0x", "0o", "0b", "0xDEAD_BEEF", "0o755", "0b1101", "1_000", "+1", "-1", "1e10", "1E-5", "3.14", "-0.0", "9223372036854775807", "-9223372036854775808",
        "1979-05-27", "07:32:00", "07:32", "1979-05-27T07:32:00Z", "1979-05-27 07:32:00", "1979-05-27T00:32:00.999999-07:00", "1979-05-27T07:32:00.5+01:30", "T", "Z",
        "a", "a.b", "\"a\".b", "'a'.b", "[a]", "[a.b]", "[[a]]", "[[a.b]]", "a = 1", "a = []", "a = {}", "a.b = 1", "x = { y = 1 }",
        "[a]\n", "[a.b]\n", "[[a]]\n", "[[a.b]]\n", "[\"a\"]", "['a']", "[ a . b ]", "[[ a ]]", "a.b.c = 1\n", "= {", "= [", "# comment\n", "\"\" = 1",
    ];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly LanguageToml.TomlParseOptions LanguageTomlOptions = new() { Version = LanguageToml.TomlVersion.V1_1 };

    private static readonly LanguageToml.TomlParseOptions LanguageToml10Options = new() { Version = LanguageToml.TomlVersion.V1_0 };

    // The block sizes of toml-utf8-reader, in addition to 1, 2 and 3 bytes
    private static readonly int[] BlockSizes = [4, 5, 16, 100];

    // The maximum depths of toml-utf8-reader and toml-document; 0 is the default
    private static readonly int[] MaxDepths = [0, 1, 2, 8];

    private static readonly string[] NumericsTokens =
    [
        "Real", "Imaginary", "real", "imaginary", "{Real = 1.0, Imaginary = 2.0}", "Magnitude", "Complex", "NullableComplex", "Complexes", "Decimal",
        "BFloat16", "Decimal32", "Decimal64", "Decimal128", "ComplexDouble", "ComplexHalf", "ComplexDecimal64", "ComplexDecimal128",
        "1.50", "0.10", "1E+400", "1E-400", "1e97", "1e308", "1.7976931348623157e308", "1234567890123456789012345678901.234", "9.999999e96",
    ];

    private static readonly TomlSerializerOptions[] NumericsOptions =
    [
        new(),
        new() { PropertyNamingPolicy = TomlNamingPolicy.CamelCase },
        new() { PropertyNameCaseInsensitive = true },
        new() { UnmappedMemberHandling = TomlUnmappedMemberHandling.Disallow },
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetUtf8ReaderSeeds() =>
    [
        .. GetSeeds(index => [(byte)(index * 37)]),
        ("deep-nesting", [0x60, .. Encoding.UTF8.GetBytes("a = " + new string('[', 100) + "1, {x = [2]}" + new string(']', 100))]),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetDocumentSeeds() =>
    [
        .. GetSeeds(index => [(byte)index]),
        FuzzSeed.FromText("arrays-of-tables", [0], "[[a]]\nx = 1\n\n[[a]]\nx = 0x2 # comment\ny.z = 'b'\n[a.t]\n[a.t.u]\nv = 1\n\n[[a]]"),
        FuzzSeed.FromText("nested-arrays-of-tables", [0], "[[a]]\n[[a.b]]\nx = 1\n[[a.b.c]]\n[[a.b]]\nx = 2\n[[a]]\n[[a.b]]\nx = 3"),
        FuzzSeed.FromText("array-of-tables-with-toml11-values", [0], "[[a]]\n\"k\\x41\" = \"\\e\"\nt = 07:30\nm = \"\"\"\na\\e\nb\"\"\"\ni = [\n  1, # comment\n  { b = 2, },\n]"),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetUtf8WriterSeeds() =>
    [
        .. GetDocumentSeeds(),
        FuzzSeed.FromText("raw-value", [0], "[1, {b = 2}]"),
        FuzzSeed.FromText("raw-value-duplicate-keys", [0], "{b = 1, b = 2}"),
        FuzzSeed.FromText("raw-value-two-values", [0], "[1] 2"),
        FuzzSeed.FromText("raw-value-surrogate-pair", [0], "['é\U0001F600', \"\uFFFD\"]"),
        FuzzSeed.FromText("raw-value-unpaired-high-surrogate", [0], "'\uD800'"),
        FuzzSeed.FromText("raw-value-unpaired-low-surrogate", [0], "['a', '\uDC00\uD800']"),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetDeserializeSeeds() => GetSeeds(index => [(byte)(index * 73), (byte)(index * 29)]);

    private static IEnumerable<(string Name, byte[] Data)> GetDifferentialSeeds() => GetSeeds(prefix: []);

    internal static IEnumerable<(string Name, byte[] Data)> GetTypedSeeds() => [.. TomlTypedFuzzTarget.GetSeeds(), .. GetSeeds(index => [(byte)index])];

    /// <summary>
    /// Byte 0: the options of the reader and the size of the blocks. Then the UTF-8 bytes of a document. Reading the document
    /// in blocks of any size gives the same tokens, flags, absolute offsets and errors as reading it in one block, the spans
    /// of the tokens are within the input and do not overlap, the getters of a token agree with each other,
    /// <see cref="Utf8TomlReader.Skip"/> lands on a token of the first pass, and reading a copy of the reader does not change
    /// the original.
    /// </summary>
    [FuzzTarget("toml-utf8-reader")]
    [FuzzSeedSource(nameof(GetUtf8ReaderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Utf8Reader(byte flags, ReadOnlySpan<byte> data)
    {
        var options = new Utf8TomlReaderOptions
        {
            CommentHandling = (flags & 1) != 0 ? TomlCommentHandling.Allow : TomlCommentHandling.Skip,
            MaxDepth = MaxDepths[(flags >> 1) & 3],
        };

        var expected = ReadUtf8Tokens(data, options, blockSize: 0, out var expectedError);
        var blockSize = BlockSizes[(flags >> 3) & 3];

        // Small blocks read a long token again for each byte, so they are limited to the inputs of a usual length
        int[] blockSizes = data.Length <= 4096 ? [1, 2, 3, blockSize] : [blockSize];
        foreach (var size in blockSizes)
        {
            var tokens = ReadUtf8Tokens(data, options, size, out var error);
            AssertSameTokens(expected, tokens, $"Reading in blocks of {size} bytes gives different tokens");
            FuzzAssert.Equal(WithoutFoundText(expectedError), WithoutFoundText(error), $"Reading in blocks of {size} bytes reports a different error");
        }

        CheckUtf8Skip(data, options, expected, expectedError, phase: (flags >> 5) & 3);
        CheckUtf8Copy(data, options, expected, expectedError, phase: (flags >> 5) & 3);
        if (options.MaxDepth == 0)
        {
            // The kinds of the containers past the 64th are not kept in the reader itself
            var deepOptions = options with { MaxDepth = 256 };
            var deepTokens = ReadUtf8Tokens(data, deepOptions, blockSize: 0, out var deepError);
            CheckUtf8Copy(data, deepOptions, deepTokens, deepError, phase: (flags >> 5) & 3);
        }
    }

    // blockSize 0 reads the input in one block, with the constructor for a complete document
    private static List<string> ReadUtf8Tokens(ReadOnlySpan<byte> data, Utf8TomlReaderOptions options, int blockSize, out string? error)
    {
        var tokens = new List<string>();
        var maxTokens = (2 * data.Length) + 16;
        if (blockSize == 0)
        {
            var reader = new Utf8TomlReader(data, options);
            FuzzAssert.True(reader.IsFinalBlock, "The reader of a complete document is not on the final block");
            error = ReadUtf8Block(ref reader, data, offset: 0, tokens, maxTokens);
            if (error is null)
            {
                FuzzAssert.False(reader.Read(), "Read returns true after the end of the document");
            }

            return tokens;
        }

        var state = new Utf8TomlReaderState(options);
        var start = 0;
        var end = Math.Min(data.Length, blockSize);
        while (true)
        {
            var isFinalBlock = end == data.Length;
            var window = data[start..end];
            var reader = new Utf8TomlReader(window, isFinalBlock, state);
            FuzzAssert.Equal((long)start, reader.BufferOffset, "BufferOffset is not the offset of the block in the document");
            error = ReadUtf8Block(ref reader, window, start, tokens, maxTokens);
            if (error is not null || isFinalBlock)
                return tokens;

            FuzzAssert.True(reader.BytesConsumed >= 0 && reader.BytesConsumed <= window.Length, $"BytesConsumed ({reader.BytesConsumed}) is outside the block ({window.Length} bytes)");
            start += (int)reader.BytesConsumed;
            state = reader.CurrentState;
            end = Math.Min(data.Length, end + blockSize);
        }
    }

    private static string? ReadUtf8Block(ref Utf8TomlReader reader, ReadOnlySpan<byte> window, int offset, List<string> tokens, int maxTokens)
    {
        var consumed = 0L;
        try
        {
            while (reader.Read())
            {
                FuzzAssert.True(tokens.Count < maxTokens, "The reader does not make progress");
                FuzzAssert.True(reader.BytesConsumed >= consumed, "BytesConsumed decreases");
                consumed = reader.BytesConsumed;
                tokens.Add(DescribeUtf8Token(ref reader, window, offset));
            }
        }
        catch (TomlException ex)
        {
            return FormatError(ex);
        }

        return null;
    }

    // The span gives the offset of the error, which the message does not
    private static string FormatError(TomlException exception) => FormatSpan(exception.Span) + " " + exception.Message;

    private static string DescribeUtf8Token(ref Utf8TomlReader reader, ReadOnlySpan<byte> window, int offset)
    {
        var type = reader.TokenType;
        var flags = reader.TokenFlags;
        var token = reader.TokenSpan;
        var value = reader.ValueSpan;
        var tokenStart = reader.TokenStartIndex;
        FuzzAssert.True(reader.BytesConsumed <= window.Length, $"BytesConsumed ({reader.BytesConsumed}) is outside the input ({window.Length} bytes)");
        FuzzAssert.True(tokenStart >= 0 && tokenStart + token.Length <= reader.BytesConsumed, $"The {type} token ({tokenStart}+{token.Length}) ends after BytesConsumed ({reader.BytesConsumed})");
        FuzzAssert.True(!token.IsEmpty, $"The {type} token is empty");
        FuzzAssert.Equal(tokenStart, OffsetOf(window, token, tokenStart), $"TokenStartIndex is not the start of TokenSpan for the {type} token");
        var valueStart = OffsetOf(window, value, tokenStart);
        FuzzAssert.True(valueStart >= tokenStart && valueStart + value.Length <= tokenStart + token.Length, $"The ValueSpan ({valueStart}+{value.Length}) of the {type} token is outside its TokenSpan ({tokenStart}+{token.Length})");
        FuzzAssert.True(type is not Utf8TomlTokenType.None, "Read returns true without a token");

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{type} [{flags}] {offset + tokenStart}+{token.Length} value={valueStart - tokenStart}+{value.Length} depth={reader.CurrentDepth} line={reader.LineNumber} last={reader.IsLastKeySegment} escaped={reader.ValueIsEscaped}");
        switch (type)
        {
            case Utf8TomlTokenType.String or Utf8TomlTokenType.PropertyName or Utf8TomlTokenType.Comment:
            {
                var decoded = reader.GetString();
                var chars = new char[value.Length];
                FuzzAssert.Equal(decoded, new string(chars, 0, reader.CopyString(chars)), $"CopyString(Span<char>) and GetString differ for the {type} token");
                var bytes = new byte[value.Length];
                var byteCount = reader.CopyString(bytes);
                FuzzAssert.Equal(decoded, StrictUtf8.GetString(bytes, 0, byteCount), $"CopyString(Span<byte>) and GetString differ for the {type} token");
                FuzzAssert.True(reader.ValueTextEquals(decoded), $"ValueTextEquals(string) is false for the value of the {type} token");
                FuzzAssert.True(reader.ValueTextEquals(bytes.AsSpan(0, byteCount)), $"ValueTextEquals(UTF-8) is false for the value of the {type} token");
                FuzzAssert.False(reader.ValueTextEquals(decoded + "\0"), $"ValueTextEquals is true for another text than the value of the {type} token");
                if ((flags & Utf8TomlTokenFlags.RawValue) != Utf8TomlTokenFlags.None)
                {
                    FuzzAssert.False(reader.ValueIsEscaped, $"The {type} token has RawValue and ValueIsEscaped");
                    FuzzAssert.Equal(decoded, StrictUtf8.GetString(value), $"The value of the {type} token has RawValue but is not its ValueSpan");
                }

                text.Append(' ').Append(FuzzText.Escape(decoded));
                break;
            }

            case Utf8TomlTokenType.Integer:
            {
                var integer = reader.GetInt64();
                FuzzAssert.True(reader.TryGetInt64(out var tried) && tried == integer, "TryGetInt64 and GetInt64 differ");
                FuzzAssert.Equal((double)integer, reader.GetDouble(), "GetDouble is not the integer");
                FuzzAssert.True(reader.TryGetDecimal(out var decimalValue) && decimalValue == integer, $"TryGetDecimal is not the integer {integer}");
                FuzzAssert.False(reader.TryGetTomlDateTime(out _), "TryGetTomlDateTime is true for an integer");
                FuzzAssert.Equal(value.StartsWith("0x"u8), (flags & Utf8TomlTokenFlags.Hexadecimal) != Utf8TomlTokenFlags.None, "The Hexadecimal flag does not match the prefix");
                FuzzAssert.Equal(value.StartsWith("0o"u8), (flags & Utf8TomlTokenFlags.Octal) != Utf8TomlTokenFlags.None, "The Octal flag does not match the prefix");
                FuzzAssert.Equal(value.StartsWith("0b"u8), (flags & Utf8TomlTokenFlags.Binary) != Utf8TomlTokenFlags.None, "The Binary flag does not match the prefix");
                FuzzAssert.Equal(value.Contains((byte)'_'), (flags & Utf8TomlTokenFlags.HasUnderscores) != Utf8TomlTokenFlags.None, "The HasUnderscores flag does not match the integer");
                text.Append(' ').Append(integer.ToString(CultureInfo.InvariantCulture));
                break;
            }

            case Utf8TomlTokenType.Float:
            {
                var number = reader.GetDouble();
                FuzzAssert.True(reader.TryGetDouble(out var tried) && BitConverter.DoubleToInt64Bits(tried) == BitConverter.DoubleToInt64Bits(number), "TryGetDouble and GetDouble differ");
                FuzzAssert.False(reader.TryGetInt64(out _), "TryGetInt64 is true for a float");
                _ = reader.TryGetDecimal(out _);
                var isSpecial = (flags & Utf8TomlTokenFlags.SpecialFloat) != Utf8TomlTokenFlags.None;
                FuzzAssert.True(!isSpecial || double.IsNaN(number) || double.IsInfinity(number), "A float with SpecialFloat is finite");
                FuzzAssert.True(!double.IsNaN(number) || isSpecial, "A NaN float does not have SpecialFloat");
                FuzzAssert.Equal(value.Contains((byte)'_'), (flags & Utf8TomlTokenFlags.HasUnderscores) != Utf8TomlTokenFlags.None, "The HasUnderscores flag does not match the float");
                if (!isSpecial)
                {
                    // The reader parses short decimals itself: the value must be the one of the BCL parser
                    var digits = StrictUtf8.GetString(value).Replace("_", "", StringComparison.Ordinal);
                    var expected = double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture);
                    FuzzAssert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(number), $"The float {digits} is not the value of double.Parse");
                }

                text.Append(' ').Append(BitConverter.DoubleToInt64Bits(number).ToString("X16", CultureInfo.InvariantCulture));
                break;
            }

            case Utf8TomlTokenType.Boolean:
            {
                var boolean = reader.GetBoolean();
                FuzzAssert.True(value.SequenceEqual(boolean ? "true"u8 : "false"u8), $"GetBoolean ({boolean}) is not the value of the token");
                text.Append(boolean ? " true" : " false");
                break;
            }

            case Utf8TomlTokenType.OffsetDateTime or Utf8TomlTokenType.LocalDateTime or Utf8TomlTokenType.LocalDate or Utf8TomlTokenType.LocalTime:
            {
                FuzzAssert.True(reader.TryGetTomlDateTime(out var dateTime), $"TryGetTomlDateTime is false for a {type} token");
                var expectedKind = type switch
                {
                    Utf8TomlTokenType.OffsetDateTime when (flags & Utf8TomlTokenFlags.UtcOffset) != Utf8TomlTokenFlags.None => TomlDateTimeKind.OffsetDateTimeByZ,
                    Utf8TomlTokenType.OffsetDateTime => TomlDateTimeKind.OffsetDateTimeByNumber,
                    Utf8TomlTokenType.LocalDateTime => TomlDateTimeKind.LocalDateTime,
                    Utf8TomlTokenType.LocalDate => TomlDateTimeKind.LocalDate,
                    _ => TomlDateTimeKind.LocalTime,
                };
                FuzzAssert.Equal(expectedKind, dateTime.Kind, $"The kind of the date-time does not match the {type} token");
                FuzzAssert.Equal(dateTime, reader.GetTomlDateTime(), "GetTomlDateTime and TryGetTomlDateTime differ");
                FuzzAssert.Equal(type is Utf8TomlTokenType.LocalDate, reader.TryGetDateOnly(out _), $"TryGetDateOnly does not match the {type} token");
                FuzzAssert.Equal(type is Utf8TomlTokenType.LocalTime, reader.TryGetTimeOnly(out _), $"TryGetTimeOnly does not match the {type} token");
                FuzzAssert.Equal(type is not Utf8TomlTokenType.LocalTime, reader.TryGetDateTimeOffset(out _), $"TryGetDateTimeOffset does not match the {type} token");
                FuzzAssert.False(reader.TryGetDouble(out _), "TryGetDouble is true for a date-time");
                CheckDateTimeValue(StrictUtf8.GetString(value), dateTime);
                text.Append(' ').Append(dateTime.ToString());
                break;
            }
        }

        if (type is not (Utf8TomlTokenType.String or Utf8TomlTokenType.PropertyName or Utf8TomlTokenType.Comment))
        {
            try
            {
                _ = reader.GetString();
                FuzzAssert.Fail($"GetString succeeds for a {type} token");
            }
            catch (InvalidOperationException)
            {
            }
        }

        if (type is not Utf8TomlTokenType.Integer)
        {
            try
            {
                _ = reader.GetInt64();
                FuzzAssert.Fail($"GetInt64 succeeds for a {type} token");
            }
            catch (InvalidOperationException)
            {
            }
        }

        return text.ToString();
    }

    // The reader parses the dates and the times itself: the value must be the one of the BCL parser
    private static void CheckDateTimeValue(string text, TomlDateTime value)
    {
        var offset = TimeSpan.Zero;
        var local = text;
        if (value.Kind is TomlDateTimeKind.OffsetDateTimeByZ)
        {
            local = text[..^1];
        }
        else if (value.Kind is TomlDateTimeKind.OffsetDateTimeByNumber)
        {
            local = text[..^6];
            offset = TimeSpan.ParseExact(text[^5..], @"hh\:mm", CultureInfo.InvariantCulture);
            offset = text[^6] == '-' ? -offset : offset;
        }

        var date = value.Kind is TomlDateTimeKind.LocalTime ? "0001-01-01" : local[..10];
        var time = value.Kind is TomlDateTimeKind.LocalTime ? local : value.Kind is TomlDateTimeKind.LocalDate ? "00:00" : local[11..];
        var fraction = time.Length > 9 ? time[9..] : "";
        fraction = fraction[..Math.Min(fraction.Length, 7)];
        time = time.Length == 5 ? time + ":00" : time[..8];
        var expected = DateTime.ParseExact(date + " " + time + "." + fraction.PadRight(7, '0'), "yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
        FuzzAssert.Equal(new DateTimeOffset(expected, offset), value.DateTime, $"The value of {text} is not the one of the BCL parser");
        FuzzAssert.Equal(offset, value.DateTime.Offset, $"The offset of {text} is not the one of the BCL parser");
        FuzzAssert.Equal(fraction.Length, value.SecondPrecision, $"The precision of {text} is not its number of digits");
    }

    // The safe APIs do not give the position of an empty span, which is then at the start of the token
    private static int OffsetOf(ReadOnlySpan<byte> buffer, ReadOnlySpan<byte> span, int emptyOffset)
    {
        if (span.IsEmpty)
            return emptyOffset;

        FuzzAssert.True(buffer.Overlaps(span, out var offset), "The span is not in the input of the reader");
        return offset;
    }

    // Skips the keys and the containers selected by the phase: the reader must land on a token of the first pass, and
    // read the tokens that follow it
    private static void CheckUtf8Skip(ReadOnlySpan<byte> data, Utf8TomlReaderOptions options, List<string> tokens, string? error, int phase)
    {
        var reader = new Utf8TomlReader(data, options);
        var index = 0;
        try
        {
            while (reader.Read())
            {
                FuzzAssert.True(index < tokens.Count, "The reader reads more tokens than the first pass");
                FuzzAssert.Equal(tokens[index], DescribeUtf8Token(ref reader, data, offset: 0), $"The reader reads a different token at {index} after Skip");
                index++;

                var type = reader.TokenType;
                var isKey = type is Utf8TomlTokenType.PropertyName && (reader.TokenFlags & Utf8TomlTokenFlags.HeaderKey) == Utf8TomlTokenFlags.None;
                if (index % 4 != phase || !(isKey || type is Utf8TomlTokenType.StartArray or Utf8TomlTokenType.StartInlineTable))
                    continue;

                var depth = reader.CurrentDepth;
                reader.Skip();
                var current = DescribeUtf8Token(ref reader, data, offset: 0);
                var position = tokens.IndexOf(current, index - 1);
                FuzzAssert.True(position >= 0, $"Skip lands on a token that the first pass does not read: {current}");
                if (type is Utf8TomlTokenType.StartArray or Utf8TomlTokenType.StartInlineTable)
                {
                    FuzzAssert.Equal(type is Utf8TomlTokenType.StartArray ? Utf8TomlTokenType.EndArray : Utf8TomlTokenType.EndInlineTable, reader.TokenType, "Skip does not land on the end of the container");
                    FuzzAssert.Equal(depth - 1, reader.CurrentDepth, "Skip does not land at the depth of the container");
                }

                index = position + 1;
            }
        }
        catch (TomlException ex)
        {
            FuzzAssert.Equal(error, FormatError(ex), "Skip reports a different error than Read");
            return;
        }

        FuzzAssert.True(error is null, $"Skip reads to the end a document that Read rejects: {error}");
        FuzzAssert.Equal(tokens.Count, index, "Skip ends before the last token");
    }

    // Copies the reader at a token selected by the phase, reads the copy to the end, then the original
    private static void CheckUtf8Copy(ReadOnlySpan<byte> data, Utf8TomlReaderOptions options, List<string> tokens, string? error, int phase)
    {
        var maxTokens = (2 * data.Length) + 16;
        var copyIndex = tokens.Count * (phase + 1) / 5;
        var reader = new Utf8TomlReader(data, options);
        for (var i = 0; i < copyIndex; i++)
        {
            FuzzAssert.True(reader.Read(), "The reader reads fewer tokens than the first pass");
        }

        var copy = reader;
        ReadUtf8Block(ref copy, data, offset: 0, tokens: [], maxTokens);

        var actual = tokens[..copyIndex];
        var actualError = ReadUtf8Block(ref reader, data, offset: 0, actual, maxTokens);
        AssertSameTokens(tokens, actual, "Reading a copy of the reader changes the tokens of the original");
        FuzzAssert.Equal(error, actualError, "Reading a copy of the reader changes the error of the original");
    }

    private static void AssertSameTokens(List<string> expected, List<string> actual, string message)
    {
        var count = Math.Min(expected.Count, actual.Count);
        for (var i = 0; i < count; i++)
        {
            FuzzAssert.Equal(expected[i], actual[i], $"{message} at {i}");
        }

        FuzzAssert.Equal(expected.Count, actual.Count, $"{message}: not the same number of tokens");
    }

    // The character an error quotes (an unexpected character, an invalid escape) stops at the end of the block: a
    // character split by the end of a block is quoted in part
    private static string? WithoutFoundText(string? error)
        => error is null ? null : FoundTextRegex().Replace(error, "`...`");

    [GeneratedRegex("(?<=, but found )`.*`$|(?<=^.*Unexpected escape character )`.*`(?= in string\\. Only)", RegexOptions.Singleline, matchTimeoutMilliseconds: 10000)]
    private static partial Regex FoundTextRegex();

    /// <summary>
    /// Byte 0: the options. Then the UTF-8 bytes of a document. A document the reader rejects is rejected, and an accepted
    /// one gives the same values with every overload, its clone, <see cref="TomlTable.Parse(ReadOnlyMemory{byte}, TomlDocumentOptions)"/>
    /// and the serializer; the elements agree with their nodes, their source spans are within the text and point to
    /// their raw text, and the text of an array of tables reads back to the same values.
    /// </summary>
    [FuzzTarget("toml-document")]
    [FuzzSeedSource(nameof(GetDocumentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Document(byte flags, ReadOnlySpan<byte> data)
    {
        var options = new TomlDocumentOptions
        {
            DuplicateKeyHandling = (flags & 1) != 0 ? TomlDuplicateKeyHandling.LastWins : TomlDuplicateKeyHandling.Error,
            MaxDepth = MaxDepths[(flags >> 1) & 3],
        };

        var bytes = data.ToArray();
        string? readerError;
        {
            var reader = new Utf8TomlReader(bytes, new Utf8TomlReaderOptions { MaxDepth = options.MaxDepth });
            readerError = ReadUtf8Block(ref reader, bytes, offset: 0, [], (2 * bytes.Length) + 16);
        }

        string? text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            FuzzAssert.True(readerError is not null, "Utf8TomlReader accepts a document that is not valid UTF-8");
            text = null;
        }

        var documentText = text is null ? null : new DocumentText(text);
        TomlDocument document;
        try
        {
            document = TomlDocument.Parse(bytes, options);
        }
        catch (TomlException ex)
        {
            if (documentText is not null)
            {
                CheckExceptionSpan(ex, documentText);
                try
                {
                    using var fromString = TomlDocument.Parse(documentText.Text, options);
                    FuzzAssert.Fail($"TomlDocument.Parse(string) accepts a document that Parse(ReadOnlyMemory<byte>) rejects: {ex.Message}");
                }
                catch (TomlException)
                {
                }
            }

            try
            {
                using var stream = new MemoryStream(bytes);
                using var fromStream = TomlDocument.Parse(stream, options);
                FuzzAssert.Fail($"TomlDocument.Parse(Stream) accepts a document that Parse(ReadOnlyMemory<byte>) rejects: {ex.Message}");
            }
            catch (TomlException)
            {
            }

            try
            {
                _ = TomlTable.Parse(bytes, options);
                FuzzAssert.Fail($"TomlTable.Parse accepts a document that TomlDocument.Parse rejects: {ex.Message}");
            }
            catch (TomlException)
            {
            }

            // Keeping the last value of a duplicate key only makes more documents valid
            if (options.DuplicateKeyHandling is TomlDuplicateKeyHandling.LastWins)
            {
                try
                {
                    using var strict = TomlDocument.Parse(bytes, options with { DuplicateKeyHandling = TomlDuplicateKeyHandling.Error });
                    FuzzAssert.Fail($"DuplicateKeyHandling.Error accepts a document that DuplicateKeyHandling.LastWins rejects: {ex.Message}");
                }
                catch (TomlException)
                {
                }
            }

            return;
        }

        FuzzAssert.True(readerError is null, $"TomlDocument accepts a document that Utf8TomlReader rejects: {readerError}");
        FuzzAssert.True(documentText is not null, "TomlDocument accepts a document that is not valid UTF-8");

        TomlNode node;
        TomlElement clone;
        using (document)
        {
            var root = document.RootElement;
            FuzzAssert.Equal(TomlValueKind.Table, root.ValueKind, "The root element is not a table");
            FuzzAssert.True(root.GetSourceSpan() is null, "The root table has a source span");
            node = TomlNode.Create(root);
            CheckElement(root, node, documentText, "$");
            _ = root.ToString();

            using (var fromString = TomlDocument.Parse(documentText.Text, options))
            {
                FuzzAssert.True(TomlNode.DeepEquals(node, TomlNode.Create(fromString.RootElement)), "TomlDocument.Parse(string) and Parse(ReadOnlyMemory<byte>) give different values");
            }

            using (var stream = new MemoryStream(bytes))
            using (var fromStream = TomlDocument.Parse(stream, options))
            {
                FuzzAssert.True(TomlNode.DeepEquals(node, TomlNode.Create(fromStream.RootElement)), "TomlDocument.Parse(Stream) and Parse(ReadOnlyMemory<byte>) give different values");
            }

            FuzzAssert.True(TomlNode.DeepEquals(node, TomlTable.Parse(bytes, options)), "TomlTable.Parse and TomlDocument.Parse give different values");
            FuzzAssert.True(TomlNode.DeepEquals(node, TomlTable.Parse(documentText.Text, options)), "TomlTable.Parse(string) and TomlDocument.Parse give different values");
            FuzzAssert.True(TomlNode.DeepEquals(node, TomlSerializer.Deserialize<TomlTable>(document)), "TomlSerializer.Deserialize<TomlTable>(TomlDocument) and TomlNode.Create give different values");

            if (options.DuplicateKeyHandling is TomlDuplicateKeyHandling.LastWins)
            {
                try
                {
                    using var strict = TomlDocument.Parse(bytes, options with { DuplicateKeyHandling = TomlDuplicateKeyHandling.Error });
                    FuzzAssert.True(TomlNode.DeepEquals(node, TomlNode.Create(strict.RootElement)), "DuplicateKeyHandling.LastWins changes the values of a document without duplicate keys");
                }
                catch (TomlException)
                {
                }
            }

            CheckMaxInputLength(bytes, documentText.Text, options);

            clone = root.Clone();
            FuzzAssert.True(TomlNode.DeepEquals(node, TomlNode.Create(clone)), "The clone of the root element gives different values");
        }

        // The clone does not depend on the disposed document
        FuzzAssert.True(TomlNode.DeepEquals(node, TomlNode.Create(clone)), "The clone of the root element gives different values once the document is disposed");
        FuzzAssert.True(TomlNode.DeepEquals(node, TomlNode.Create(clone.Clone())), "The clone of a clone gives different values");
    }

    // A valid document is accepted when MaxInputLength is its length, and rejected before it is parsed when the limit is one less:
    // characters for a string, bytes for UTF-8 bytes and a stream
    private static void CheckMaxInputLength(byte[] bytes, string text, TomlDocumentOptions options)
    {
        using (TomlDocument.Parse(bytes, options with { MaxInputLength = bytes.Length }))
        using (TomlDocument.Parse(text, options with { MaxInputLength = text.Length }))
        using (var stream = new MemoryStream(bytes))
        using (TomlDocument.Parse(stream, options with { MaxInputLength = bytes.Length }))
        {
        }

        if (bytes.Length > 1)
        {
            var bytesOptions = options with { MaxInputLength = bytes.Length - 1 };
            FuzzAssert.True(ThrowsTooLong(() => TomlDocument.Parse(bytes, bytesOptions)), "TomlDocument.Parse(ReadOnlyMemory<byte>) accepts input longer than MaxInputLength");
            FuzzAssert.True(ThrowsTooLong(() => TomlDocument.Parse(new MemoryStream(bytes), bytesOptions)), "TomlDocument.Parse(Stream) accepts input longer than MaxInputLength");
        }

        if (text.Length > 1)
        {
            var textOptions = options with { MaxInputLength = text.Length - 1 };
            FuzzAssert.True(ThrowsTooLong(() => TomlDocument.Parse(text, textOptions)), "TomlDocument.Parse(string) accepts input longer than MaxInputLength");
        }

        static bool ThrowsTooLong(Func<TomlDocument> parse)
        {
            try
            {
                parse().Dispose();
                return false;
            }
            catch (TomlException ex)
            {
                return ex.Message.Contains(nameof(TomlDocumentOptions.MaxInputLength), StringComparison.Ordinal);
            }
        }
    }

    private static void CheckElement(TomlElement element, TomlNode node, DocumentText text, string path)
    {
        FuzzAssert.Equal(node.GetValueKind(), element.ValueKind, $"The kind of {path} differs from its node");
        if (path is not "$")
        {
            CheckSpan(element, text, path);
        }

        switch (element.ValueKind)
        {
            case TomlValueKind.Table:
            {
                var table = (TomlTable)node;
                FuzzAssert.Equal(table.Count, element.GetPropertyCount(), $"GetPropertyCount of {path} is not the number of its keys");
                FuzzAssert.Equal(table.IsInline, element.IsInlineTable, $"IsInlineTable of {path} differs from its node");
                FuzzAssert.False(element.IsArrayOfTables, $"The table {path} is an array of tables");
                var count = 0;
                foreach (var property in element.EnumerateTable())
                {
                    count++;
                    var name = property.Name;
                    var utf8Name = Encoding.UTF8.GetBytes(name);
                    var childPath = path + "." + FuzzText.Escape(name);
                    FuzzAssert.True(element.TryGetProperty(name, out var byName) && byName == property.Value, $"TryGetProperty(string) does not find {childPath}");
                    FuzzAssert.True(element.TryGetProperty(utf8Name, out var byUtf8Name) && byUtf8Name == property.Value, $"TryGetProperty(UTF-8) does not find {childPath}");
                    FuzzAssert.True(element.GetProperty(name) == property.Value, $"GetProperty does not find {childPath}");
                    FuzzAssert.Equal(table.ContainsKey(name + "\0"), element.TryGetProperty(name + "\0", out _), $"TryGetProperty finds another key than {childPath}");
                    FuzzAssert.True(property.NameEquals(name) && property.NameEquals(utf8Name), $"NameEquals is false for the name of {childPath}");
                    FuzzAssert.False(property.NameEquals(name + "\0"), $"NameEquals is true for another name than {childPath}");
                    FuzzAssert.True(table.TryGetValue(name, out var child), $"The node of {path} has no key {FuzzText.Escape(name)}");
                    CheckElement(property.Value, child, text, childPath);
                }

                FuzzAssert.Equal(table.Count, count, $"EnumerateTable does not enumerate every key of {path}");
                break;
            }

            case TomlValueKind.Array:
            {
                FuzzAssert.Equal(node is TomlTableArray, element.IsArrayOfTables, $"IsArrayOfTables of {path} differs from its node");
                var length = element.GetArrayLength();
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    // The indexer walks the elements from the first one
                    if (index < 8)
                    {
                        FuzzAssert.True(element[index] == item, $"The indexer and EnumerateArray differ at {path}[{index}]");
                    }

                    var child = node is TomlTableArray tableArray ? tableArray[index] : ((TomlArray)node)[index];
                    CheckElement(item, child, text, $"{path}[{index}]");
                    index++;
                }

                FuzzAssert.Equal(length, index, $"GetArrayLength of {path} is not the number of its elements");
                if (element.IsArrayOfTables)
                {
                    CheckArrayOfTablesText(element, node, path);
                }

                break;
            }

            case TomlValueKind.String:
            {
                var value = element.GetString();
                FuzzAssert.True(element.ValueEquals(value) && element.ValueEquals(Encoding.UTF8.GetBytes(value)), $"ValueEquals is false for the value of {path}");
                FuzzAssert.False(element.ValueEquals(value + "\0"), $"ValueEquals is true for another value than {path}");
                FuzzAssert.Equal(value, element.ToString(), $"ToString is not the value of the string {path}");
                break;
            }

            case TomlValueKind.Integer:
            {
                var value = element.GetInt64();
                FuzzAssert.True(element.TryGetInt64(out var tried) && tried == value, $"TryGetInt64 and GetInt64 differ for {path}");
                FuzzAssert.Equal(value is >= int.MinValue and <= int.MaxValue, element.TryGetInt32(out _), $"TryGetInt32 does not match the value of {path}");
                FuzzAssert.Equal((double)value, element.GetDouble(), $"GetDouble is not the integer {path}");
                FuzzAssert.True(element.TryGetDecimal(out var decimalValue) && decimalValue == value, $"TryGetDecimal is not the integer {path}");
                break;
            }

            case TomlValueKind.Float:
                FuzzAssert.False(element.TryGetInt64(out _), $"TryGetInt64 is true for the float {path}");
                FuzzAssert.True(element.TryGetDouble(out _), $"TryGetDouble is false for the float {path}");
                _ = element.TryGetDecimal(out _);
                break;

            case TomlValueKind.Boolean:
                FuzzAssert.Equal(element.GetBoolean() ? "true" : "false", element.ToString(), $"ToString is not the boolean {path}");
                break;

            default:
                FuzzAssert.True(element.TryGetTomlDateTime(out var dateTime), $"TryGetTomlDateTime is false for {path}");
                FuzzAssert.Equal(element.ValueKind switch
                {
                    TomlValueKind.OffsetDateTime => dateTime.Kind is TomlDateTimeKind.OffsetDateTimeByZ or TomlDateTimeKind.OffsetDateTimeByNumber,
                    TomlValueKind.LocalDateTime => dateTime.Kind is TomlDateTimeKind.LocalDateTime,
                    TomlValueKind.LocalDate => dateTime.Kind is TomlDateTimeKind.LocalDate,
                    _ => dateTime.Kind is TomlDateTimeKind.LocalTime,
                }, true, $"The kind of the date-time {path} ({dateTime.Kind}) does not match its element ({element.ValueKind})");
                break;
        }
    }

    // The offsets, lines and columns count UTF-16 code units of the text without its byte order mark, and the end is inclusive
    // The text of an array of tables is a value: an array of inline tables
    private static void CheckArrayOfTablesText(TomlElement element, TomlNode node, string path)
    {
        var text = "a = " + element.ToString();
        CheckWrittenToml(text, default, $"ToString of {path}");
        using var document = ParseWritten(Encoding.UTF8.GetBytes(text), text);
        var root = document.RootElement;
        FuzzAssert.Equal(1, root.GetPropertyCount(), $"ToString of {path} is not a single value: {FuzzAssert.Format(text)}");
        var value = root.GetProperty("a");
        FuzzAssert.Equal(text[4..], value.GetRawText(), $"ToString of {path} contains more than a value");
        FuzzAssert.Equal(Canonicalize(node, tableArraysAsArrays: true), Canonicalize(TomlNode.Create(value), tableArraysAsArrays: true), $"ToString of {path} reads back to different values: {FuzzAssert.Format(text)}");
    }

    private static void CheckSpan(TomlElement element, DocumentText text, string path)
    {
        var span = element.GetSourceSpan();
        FuzzAssert.True(span is not null, $"{path} has no source span");
        var start = span.Value.Start;
        var end = span.Value.End;
        FuzzAssert.True(start.Offset >= 0 && start.Offset <= end.Offset && end.Offset < text.Content.Length, $"The span {FormatSpan(span)} of {path} is outside the text ({text.Content.Length} characters)");
        CheckPosition(start, text, $"The start of the span of {path}");
        CheckPosition(end, text, $"The end of the span of {path}");

        var raw = element.GetRawText();
        if (raw.Length > 0)
        {
            FuzzAssert.Equal(raw, text.Content.Substring(start.Offset, end.Offset - start.Offset + 1), $"The span {FormatSpan(span)} of {path} is not its raw text");
        }
    }

    private static void CheckPosition(TomlTextPosition position, DocumentText text, string message)
    {
        var line = text.GetLine(position.Offset);
        FuzzAssert.Equal(line, position.Line, $"{message} ({position.Offset}) is not on its line");
        FuzzAssert.Equal(position.Offset - text.LineStarts[line], position.Column, $"{message} ({position.Offset}) is not on its column");
    }

    private static void CheckExceptionSpan(TomlException exception, DocumentText text)
    {
        if (exception.Span is not { } span)
            return;

        FuzzAssert.True(span.Start.Offset >= 0 && span.Start.Offset <= span.End.Offset && span.End.Offset <= text.Content.Length, $"The span {FormatSpan(span)} of the error is outside the text ({text.Content.Length} characters): {exception.Message}");
    }

    /// <summary>
    /// Byte 0: the options of the writer. Then the UTF-8 bytes of a document. A document written with
    /// <see cref="TomlDocument.WriteTo"/> reads back to the same values, is TOML 1.0, and writes the same text again. The input
    /// written as a string with every <see cref="TomlStringStyle"/>, as a key, a dotted key and a header, and its first bytes
    /// written as numbers, read back to the same values. The input written as a raw value is either rejected or copied unchanged.
    /// </summary>
    [FuzzTarget("toml-utf8-writer")]
    [FuzzSeedSource(nameof(GetUtf8WriterSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Utf8Writer(byte flags, ReadOnlySpan<byte> data)
    {
        var options = new Utf8TomlWriterOptions
        {
            NewLine = (flags & 1) != 0 ? TomlNewLineKind.CrLf : TomlNewLineKind.Lf,
            AllowHexEscapes = (flags & 2) != 0,
        };

        WriteDocument(data.ToArray(), options);
        WriteStrings(data, options);
        WriteRawValues(data, options);
        WriteNumbers(data, options);
    }

    private static void WriteDocument(byte[] bytes, Utf8TomlWriterOptions options)
    {
        TomlDocument document;
        try
        {
            document = TomlDocument.Parse(bytes);
        }
        catch (TomlException)
        {
            return;
        }

        using (document)
        {
            var written = WriteToBytes(document.WriteTo, options);
            using (var stream = new MemoryStream())
            {
                using (var writer = new Utf8TomlWriter(stream, options))
                {
                    document.WriteTo(writer);
                    FuzzAssert.Equal(0L, stream.Length, "The writer writes to the stream before it is flushed");
                }

                FuzzAssert.True(stream.ToArray().AsSpan().SequenceEqual(written), "Writing to a stream and to an IBufferWriter give different bytes");
            }

            var writtenText = Encoding.UTF8.GetString(written);
            CheckWrittenToml(writtenText, options, "TomlDocument.WriteTo");

            TomlDocument reloaded;
            try
            {
                reloaded = TomlDocument.Parse(written);
            }
            catch (TomlException ex)
            {
                throw new FuzzAssertionException($"The written document cannot be read back: {ex.Message}{Environment.NewLine}{FuzzAssert.Format(writtenText)}", ex);
            }

            using (reloaded)
            {
                FuzzAssert.True(TomlNode.DeepEquals(TomlNode.Create(document.RootElement), TomlNode.Create(reloaded.RootElement)), $"The written document reads back to different values: {FuzzAssert.Format(writtenText)}");
                var rewritten = WriteToBytes(reloaded.WriteTo, options);
                FuzzAssert.Equal(writtenText, Encoding.UTF8.GetString(rewritten), "Writing the written document again gives a different text");
            }
        }
    }

    // A TOML 1.0 reader accepts the output, unless the writer may use the escapes of TOML 1.1
    private static void CheckWrittenToml(string text, Utf8TomlWriterOptions options, string source)
    {
        var diagnostics = LanguageToml.TomlSyntaxTree.ParseText(text, options.AllowHexEscapes ? LanguageTomlOptions : LanguageToml10Options).GetDiagnostics();
        if (diagnostics.Length > 0 && !diagnostics.Any(diagnostic => diagnostic.Id is "TOML0012"))
        {
            FuzzAssert.Fail($"{source} writes TOML that Meziantou.Framework.Language.Toml rejects: {string.Join(" | ", diagnostics.Select(d => d.Id + " " + d.Message))}{Environment.NewLine}{FuzzAssert.Format(text)}");
        }
    }

    private static byte[] WriteToBytes(Action<Utf8TomlWriter> write, Utf8TomlWriterOptions options)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer, options))
        {
            write(writer);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteStrings(ReadOnlySpan<byte> data, Utf8TomlWriterOptions options)
    {
        var value = FuzzText.Decode(data);
        var hasUnpairedSurrogate = HasUnpairedSurrogate(value);
        var isValidUtf8 = System.Text.Unicode.Utf8.IsValid(data);
        foreach (var style in Enum.GetValues<TomlStringStyle>())
        {
            if (hasUnpairedSurrogate)
            {
                AssertWriteThrows<TomlException>(writer => { writer.WritePropertyName("k"); writer.WriteStringValue(value, style); }, options, $"WriteStringValue({style}) accepts an unpaired surrogate");
                continue;
            }

            var written = WriteToBytes(writer => { writer.WritePropertyName("k"); writer.WriteStringValue(value, style); }, options);
            var text = Encoding.UTF8.GetString(written);
            CheckWrittenToml(text, options, $"WriteStringValue({style})");
            using (var document = ParseWritten(written, text))
            {
                var element = document.RootElement.GetProperty("k");
                FuzzAssert.Equal(value, element.GetString(), $"A string written with {style} reads back to a different value: {FuzzAssert.Format(text)}");
                var valueFlags = element.ValueFlags;
                var isMultiline = (valueFlags & Utf8TomlTokenFlags.Multiline) != Utf8TomlTokenFlags.None;
                var isLiteral = (valueFlags & Utf8TomlTokenFlags.Literal) != Utf8TomlTokenFlags.None;
                var expectedStyle = style switch
                {
                    TomlStringStyle.Basic => !isLiteral && !isMultiline,
                    TomlStringStyle.MultilineBasic => !isLiteral && isMultiline,
                    TomlStringStyle.Literal => !isMultiline,
                    _ => isMultiline == isLiteral,
                };
                FuzzAssert.True(expectedStyle, $"A string written with {style} is written as {valueFlags}: {FuzzAssert.Format(text)}");
            }

            if (isValidUtf8)
            {
                var data2 = data.ToArray();
                var fromUtf8 = WriteToBytes(writer => { writer.WritePropertyName("k"u8); writer.WriteStringValue(data2, style); }, options);
                FuzzAssert.Equal(text, Encoding.UTF8.GetString(fromUtf8), $"The UTF-8 and UTF-16 overloads of WriteStringValue({style}) write different texts");
            }
        }

        if (!isValidUtf8)
        {
            var data2 = data.ToArray();
            AssertWriteThrows<ArgumentException>(writer => { writer.WritePropertyName("k"u8); writer.WriteStringValue(data2); }, options, "WriteStringValue(UTF-8) accepts invalid UTF-8");
            AssertWriteThrows<ArgumentException>(writer => writer.WritePropertyName(data2), options, "WritePropertyName(UTF-8) accepts invalid UTF-8");
        }

        if (hasUnpairedSurrogate)
        {
            AssertWriteThrows<TomlException>(writer => writer.WritePropertyName(value), options, "WritePropertyName accepts an unpaired surrogate");
            AssertWriteThrows<TomlException>(writer => writer.WriteTableHeader(value), options, "WriteTableHeader accepts an unpaired surrogate");
            return;
        }

        // The input as a key, a dotted key, a table header and an array-of-tables header
        {
            var written = WriteToBytes(writer => { writer.WritePropertyName(value); writer.WriteIntegerValue(1); }, options);
            var text = Encoding.UTF8.GetString(written);
            CheckWrittenToml(text, options, "WritePropertyName");
            using (var document = ParseWritten(written, text))
            {
                var root = document.RootElement;
                FuzzAssert.Equal(1, root.GetPropertyCount(), $"A key reads back to {root.GetPropertyCount()} keys: {FuzzAssert.Format(text)}");
                foreach (var property in root.EnumerateTable())
                {
                    FuzzAssert.Equal(value, property.Name, $"A key reads back to a different key: {FuzzAssert.Format(text)}");
                    FuzzAssert.Equal(1L, property.Value.GetInt64(), "A key reads back to a different value");
                }
            }

            if (isValidUtf8)
            {
                var data2 = data.ToArray();
                var fromUtf8 = WriteToBytes(writer => { writer.WritePropertyName(data2); writer.WriteIntegerValue(1); }, options);
                FuzzAssert.Equal(text, Encoding.UTF8.GetString(fromUtf8), "The UTF-8 and UTF-16 overloads of WritePropertyName write different texts");
            }
        }

        {
            var written = WriteToBytes(writer => { writer.WriteDottedPropertyName(value, value); writer.WriteIntegerValue(2); }, options);
            var text = Encoding.UTF8.GetString(written);
            CheckWrittenToml(text, options, "WriteDottedPropertyName");
            using var document = ParseWritten(written, text);
            var root = document.RootElement;
            FuzzAssert.True(root.GetPropertyCount() == 1 && root.TryGetProperty(value, out var table) && table.ValueKind is TomlValueKind.Table && table.GetPropertyCount() == 1 && table.TryGetProperty(value, out var item) && item.ValueKind is TomlValueKind.Integer && item.GetInt64() == 2, $"A dotted key reads back to a different key: {FuzzAssert.Format(text)}");
        }

        {
            // The key of the value is not the key of the sub-table
            var key = string.Equals(value, "k", StringComparison.Ordinal) ? "v" : "k";
            var written = WriteToBytes(writer => { writer.WriteTableHeader(value); writer.WritePropertyName(key); writer.WriteStringValue(value); writer.WriteTableHeader(value, value); }, options);
            var text = Encoding.UTF8.GetString(written);
            CheckWrittenToml(text, options, "WriteTableHeader");
            using var document = ParseWritten(written, text);
            var root = document.RootElement;
            if (!(root.GetPropertyCount() == 1 && root.TryGetProperty(value, out var table) && table.ValueKind is TomlValueKind.Table && table.GetPropertyCount() == 2 && table.TryGetProperty(key, out var item) && item.ValueKind is TomlValueKind.String))
            {
                FuzzAssert.Fail($"A table header reads back to a different table: {FuzzAssert.Format(text)}");
                return;
            }

            FuzzAssert.Equal(value, item.GetString(), $"A table header reads back to a different value: {FuzzAssert.Format(text)}");
            FuzzAssert.True(table.TryGetProperty(value, out var subTable) && subTable.ValueKind is TomlValueKind.Table && !subTable.IsInlineTable, $"A table header with two keys reads back to a different table: {FuzzAssert.Format(text)}");
        }

        {
            var written = WriteToBytes(writer => { writer.WriteArrayOfTablesHeader(value); writer.WritePropertyName("k"); writer.WriteIntegerValue(1); writer.WriteArrayOfTablesHeader(value); }, options);
            var text = Encoding.UTF8.GetString(written);
            CheckWrittenToml(text, options, "WriteArrayOfTablesHeader");
            using var document = ParseWritten(written, text);
            var root = document.RootElement;
            FuzzAssert.True(root.GetPropertyCount() == 1 && root.TryGetProperty(value, out var array) && array.IsArrayOfTables && array.GetArrayLength() == 2 && array[0].GetPropertyCount() == 1 && array[1].GetPropertyCount() == 0, $"An array-of-tables header reads back to a different array: {FuzzAssert.Format(text)}");
        }
    }

    private static void WriteRawValues(ReadOnlySpan<byte> data, Utf8TomlWriterOptions options)
    {
        var value = FuzzText.Decode(data);
        if (HasUnpairedSurrogate(value))
        {
            AssertWriteThrows<TomlException>(writer => { writer.WritePropertyName("k"); writer.WriteRawValue(value); }, options, "WriteRawValue accepts an unpaired surrogate");
            AssertWriteThrows<TomlException>(writer => { writer.WritePropertyName("k"); writer.WriteRawValue(value, skipInputValidation: true); }, options, "WriteRawValue accepts an unpaired surrogate when it does not validate the value");
            return;
        }

        var expected = "k = " + value + (options.NewLine is TomlNewLineKind.CrLf ? "\r\n" : "\n");
        var notValidated = WriteToBytes(writer => { writer.WritePropertyName("k"); writer.WriteRawValue(value, skipInputValidation: true); }, options);
        FuzzAssert.Equal(expected, Encoding.UTF8.GetString(notValidated), "WriteRawValue changes a value that it does not validate");

        byte[] written;
        try
        {
            written = WriteToBytes(writer => { writer.WritePropertyName("k"); writer.WriteRawValue(value); }, options);
        }
        catch (TomlException)
        {
            AssertWriteThrows<TomlException>(writer => { writer.WritePropertyName("k"); writer.WriteRawValue(value); }, options, "WriteRawValue accepts a value that it rejected");
            return;
        }

        var text = Encoding.UTF8.GetString(written);
        FuzzAssert.Equal(expected, text, "WriteRawValue changes the value");
        try
        {
            using var document = TomlDocument.Parse(written);
            FuzzAssert.Equal(1, document.RootElement.GetPropertyCount(), $"A raw value reads back to more than a value: {FuzzAssert.Format(text)}");
            FuzzAssert.Equal(value, document.RootElement.GetProperty("k").GetRawText(), $"A raw value reads back to a different text: {FuzzAssert.Format(text)}");
        }
        catch (TomlException ex) when (ex.Message.Contains("is already defined", StringComparison.Ordinal))
        {
            // The writer does not check the duplicate keys
        }
    }

    private static void WriteNumbers(ReadOnlySpan<byte> data, Utf8TomlWriterOptions options)
    {
        if (data.Length < 8)
            return;

        var integer = BinaryPrimitives.ReadInt64LittleEndian(data);
        var number = BitConverter.Int64BitsToDouble(integer);
        var single = BitConverter.Int32BitsToSingle((int)integer);
        var written = WriteToBytes(writer =>
        {
            foreach (var format in Enum.GetValues<TomlIntegerFormat>())
            {
                writer.WritePropertyName(format.ToString());
                writer.WriteIntegerValue(integer, format);
            }

            writer.WritePropertyName("double");
            writer.WriteFloatValue(number);
            writer.WritePropertyName("single");
            writer.WriteFloatValue(single);
            writer.WritePropertyName("array");
            writer.WriteStartArray();
            writer.WriteIntegerValue(integer);
            writer.WriteFloatValue(number);
            writer.WriteStartInlineTable();
            writer.WritePropertyName("a");
            writer.WriteBooleanValue((integer & 1) != 0);
            writer.WriteEndInlineTable();
            writer.WriteEndArray();
        }, options);

        var text = Encoding.UTF8.GetString(written);
        CheckWrittenToml(text, options, "The number writers");
        using var document = ParseWritten(written, text);
        var root = document.RootElement;
        foreach (var format in Enum.GetValues<TomlIntegerFormat>())
        {
            FuzzAssert.Equal(integer, root.GetProperty(format.ToString()).GetInt64(), $"An integer written in {format} reads back to a different value: {FuzzAssert.Format(text)}");
        }

        AssertSameDouble(number, root.GetProperty("double").GetDouble(), $"A double reads back to a different value: {FuzzAssert.Format(text)}");
        var readSingle = (float)root.GetProperty("single").GetDouble();
        FuzzAssert.True(float.IsNaN(single) ? float.IsNaN(readSingle) : BitConverter.SingleToInt32Bits(single) == BitConverter.SingleToInt32Bits(readSingle), $"A float reads back to a different value: {FuzzAssert.Format(text)}");
        var array = root.GetProperty("array");
        FuzzAssert.True(array.GetArrayLength() == 3 && array[0].GetInt64() == integer && array[2].IsInlineTable && array[2].GetProperty("a").GetBoolean() == ((integer & 1) != 0), $"An array reads back to a different value: {FuzzAssert.Format(text)}");
        AssertSameDouble(number, array[1].GetDouble(), $"A double in an array reads back to a different value: {FuzzAssert.Format(text)}");
    }

    private static void AssertSameDouble(double expected, double actual, string message)
    {
        FuzzAssert.True(double.IsNaN(expected) ? double.IsNaN(actual) : BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual), $"{message}{Environment.NewLine}Expected: {expected.ToString("R", CultureInfo.InvariantCulture)}{Environment.NewLine}Actual:   {actual.ToString("R", CultureInfo.InvariantCulture)}");
    }

    private static TomlDocument ParseWritten(byte[] written, string text)
    {
        try
        {
            return TomlDocument.Parse(written);
        }
        catch (TomlException ex)
        {
            throw new FuzzAssertionException($"The written TOML cannot be read back: {ex.Message}{Environment.NewLine}{FuzzAssert.Format(text)}", ex);
        }
    }

    private static void AssertWriteThrows<TException>(Action<Utf8TomlWriter> write, Utf8TomlWriterOptions options, string message)
        where TException : Exception
    {
        var hasThrown = false;
        var written = WriteToBytes(
            writer =>
            {
                writer.WritePropertyName("before");
                writer.WriteIntegerValue(1);
                try
                {
                    write(writer);
                }
                catch (TException)
                {
                    hasThrown = true;
                }

                // The call that throws writes nothing: when it is the value, its key still needs one
                try
                {
                    writer.WriteIntegerValue(2);
                }
                catch (InvalidOperationException)
                {
                    writer.WritePropertyName("after");
                    writer.WriteIntegerValue(2);
                }
            },
            options);
        FuzzAssert.True(hasThrown, message);

        var text = Encoding.UTF8.GetString(written);
        using var document = ParseWritten(written, text);
        FuzzAssert.Equal(2, document.RootElement.GetPropertyCount(), $"A call that throws changes the document: {FuzzAssert.Format(text)}");
        foreach (var property in document.RootElement.EnumerateTable())
        {
            FuzzAssert.Equal(property.NameEquals("before") ? 1L : 2L, property.Value.GetInt64(), $"A call that throws changes the values: {FuzzAssert.Format(text)}");
        }
    }

    private static bool HasUnpairedSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Byte 0: the options of the writer. Then the UTF-8 bytes of a document. The table of a document writes TOML that reads
    /// back to the same table, with <see cref="TomlNode.ToTomlString"/> and with the serializer, and the nodes are linked to
    /// their parents. The bytes of the document are also the bits of values of the scalar types.
    /// </summary>
    [FuzzTarget("toml-nodes")]
    [FuzzSeedSource(nameof(GetDocumentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Nodes(byte flags, ReadOnlySpan<byte> data)
    {
        var options = new Utf8TomlWriterOptions
        {
            NewLine = (flags & 1) != 0 ? TomlNewLineKind.CrLf : TomlNewLineKind.Lf,
            AllowHexEscapes = (flags & 2) != 0,
        };

        CheckScalars(data);
        CheckTableOperations(data);
        CheckTableKeys(data);

        TomlTable table;
        try
        {
            table = TomlTable.Parse(data.ToArray());
        }
        catch (TomlException)
        {
            return;
        }

        CheckArrayOperations((TomlTable)table.DeepClone(), data);
        CheckArrayOperations(TomlTable.Parse(data.ToArray()), data);

        CheckParents(table, table);
        CheckInlineTable(table, options);
        CheckRepeatedKeys(table);

        var text = table.ToTomlString(options);
        CheckWrittenToml(text, options, "ToTomlString");
        var reloaded = ParseTable(text, "ToTomlString");
        FuzzAssert.True(TomlNode.DeepEquals(table, reloaded), $"ToTomlString writes a table that reads back to different values: {FuzzAssert.Format(text)}");
        FuzzAssert.Equal(text, reloaded.ToTomlString(options), "Writing the reloaded table gives a different text");

        var serialized = TomlSerializer.Serialize(table);
        var fromSerialized = ParseTable(serialized, "TomlSerializer.Serialize");
        FuzzAssert.True(TomlNode.DeepEquals(table, fromSerialized), $"TomlSerializer.Serialize writes a table that reads back to different values: {FuzzAssert.Format(serialized)}");
        FuzzAssert.True(TomlNode.DeepEquals(table, TomlSerializer.Deserialize<TomlTable>(serialized)), $"TomlSerializer.Deserialize reads the serialized table to different values: {FuzzAssert.Format(serialized)}");
        FuzzAssert.Equal(serialized, Encoding.UTF8.GetString(TomlSerializer.SerializeToUtf8Bytes(table)), "SerializeToUtf8Bytes and Serialize write different texts");
        var buffer = new ArrayBufferWriter<byte>();
        TomlSerializer.Serialize(buffer, table);
        FuzzAssert.Equal(serialized, Encoding.UTF8.GetString(buffer.WrittenSpan), "Serialize(IBufferWriter) and Serialize write different texts");

        var clone = (TomlTable)table.DeepClone();
        FuzzAssert.True(clone.Parent is null && TomlNode.DeepEquals(table, clone), "DeepClone gives a different table");
        CheckParents(clone, clone);
        var key = "\0fuzz";
        while (clone.ContainsKey(key))
        {
            key += "\0";
        }

        clone.Add(key, 1);
        FuzzAssert.False(TomlNode.DeepEquals(table, clone), "DeepEquals is true for tables that do not have the same keys");
    }

    // The names of the keys are shared between the tables of a large document: each table keeps its own keys, in their order
    private static void CheckRepeatedKeys(TomlTable table)
    {
        const int MinKeyCount = 300;
        var names = table.Select(property => property.Key).Take(MinKeyCount).ToArray();
        if (names.Length == 0)
            return;

        var items = new TomlTableArray();
        for (var i = 0; i * names.Length < MinKeyCount; i++)
        {
            var item = new TomlTable();
            for (var j = 0; j < names.Length; j++)
            {
                item.Add(names[(i + j) % names.Length], j);
            }

            items.Add(item);
        }

        var root = new TomlTable { ["items"] = items };
        var toml = root.ToTomlString();
        var reloaded = (TomlTableArray)ParseTable(toml, "ToTomlString")["items"]!;
        FuzzAssert.Equal(items.Count, reloaded.Count, "The document does not have its tables");
        for (var i = 0; i < items.Count; i++)
        {
            FuzzAssert.True(items[i].Select(property => property.Key).SequenceEqual(reloaded[i].Select(property => property.Key), StringComparer.Ordinal), $"The table {i} does not have its keys: {FuzzAssert.Format(toml)}");
        }
    }

    // Each byte adds, replaces or removes a key: the table has the same keys as a list, in the same order
    private static void CheckTableOperations(ReadOnlySpan<byte> data)
    {
        var table = new TomlTable();
        var expected = new List<(string Key, long Value)>();
        foreach (var operation in data[..Math.Min(data.Length, 256)])
        {
            var key = "k" + (operation & 0x1F).ToString(CultureInfo.InvariantCulture);
            var index = expected.FindIndex(entry => entry.Key == key);
            FuzzAssert.Equal(index >= 0, table.ContainsKey(key), "The table does not have the keys that were added");
            if ((operation & 0x60) == 0)
            {
                FuzzAssert.Equal(index >= 0, table.Remove(key), "Remove does not return whether the key was in the table");
                if (index >= 0)
                {
                    expected.RemoveAt(index);
                }
            }
            else if (index >= 0)
            {
                table[key] = operation;
                expected[index] = (key, operation);
            }
            else
            {
                table.Add(key, operation);
                expected.Add((key, operation));
            }
        }

        FuzzAssert.Equal(expected.Count, table.Count, "The table does not have the number of keys that were added");
        var position = 0;
        foreach (var (key, value) in table)
        {
            FuzzAssert.Equal(expected[position], (key, value.GetValue<long>()), "The table does not keep the order of the keys");
            FuzzAssert.True(ReferenceEquals(value, table[key]), "The table finds the value of another key");
            position++;
        }
    }

    // Each byte is a key of a table: it is found again when the table has few keys, which are compared with each other, and when it
    // has more, which are in a hash table
    private static void CheckTableKeys(ReadOnlySpan<byte> data)
    {
        var keys = data[..Math.Min(data.Length, 64)].ToArray();
        var names = new List<string>();
        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        var hasDuplicate = false;
        var builder = new StringBuilder();
        for (var i = 0; i < keys.Length; i++)
        {
            // Many keys have the same length and the same first, middle and last characters, and some are written with an escape sequence
            var digits = (keys[i] & 0x3F).ToString("00", CultureInfo.InvariantCulture);
            var name = "k" + digits + "-" + digits + "k";
            builder.Append((keys[i] & 0x40) != 0 ? "\"\\u006B" + name[1..] + "\"" : name).Append(CultureInfo.InvariantCulture, $" = {i}\n");
            if (!values.TryAdd(name, i))
            {
                hasDuplicate = true;
                values[name] = i;
            }
            else
            {
                names.Add(name);
            }
        }

        var toml = builder.ToString();
        using var document = TomlDocument.Parse(toml, new TomlDocumentOptions { DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins });
        FuzzAssert.True(document.RootElement.EnumerateTable().Select(property => property.Name).SequenceEqual(names, StringComparer.Ordinal), $"The table does not have the keys of the document: {FuzzAssert.Format(toml)}");
        foreach (var (name, value) in values)
        {
            FuzzAssert.Equal(value, document.RootElement.GetProperty(name).GetInt64(), "The table does not have the last value of a key");
        }

        try
        {
            using var strictDocument = TomlDocument.Parse(toml);
            FuzzAssert.False(hasDuplicate, $"A duplicate key is accepted: {FuzzAssert.Format(toml)}");
        }
        catch (TomlException ex)
        {
            FuzzAssert.True(hasDuplicate, $"A key is reported as a duplicate: {ex.Message}");
        }
    }

    // Each byte reads or changes the arrays of the document: they have the same elements as a list
    private static void CheckArrayOperations(TomlTable table, ReadOnlySpan<byte> data)
    {
        var operations = data[..Math.Min(data.Length, 64)];
        foreach (var array in GetArrays(table).Take(8).ToArray())
        {
            var expected = new List<TomlNode>();
            for (var i = 0; i < array.Count; i++)
            {
                expected.Add(array[i]);
            }

            foreach (var operation in operations)
            {
                var index = expected.Count == 0 ? 0 : (operation >> 3) % expected.Count;
                switch (operation & 7)
                {
                    case 0:
                        array.Add(operation);
                        expected.Add(array[^1]);
                        break;
                    case 1:
                        TomlNode inserted = operation;
                        array.Insert(index, inserted);
                        expected.Insert(index, inserted);
                        break;
                    case 2 when expected.Count > 0:
                        var removed = expected[index];
                        FuzzAssert.True(array.Remove(removed), "Remove does not find an element of the array");
                        FuzzAssert.True(removed.Parent is null, "A removed element keeps its parent");
                        expected.RemoveAt(index);
                        break;
                    case 3 when expected.Count > 0:
                        TomlNode replacement = operation;
                        array[index] = replacement;
                        expected[index] = replacement;
                        break;
                    case 4:
                        var copy = new TomlNode[expected.Count];
                        array.CopyTo(copy, 0);
                        FuzzAssert.True(copy.SequenceEqual(expected, ReferenceEqualityComparer.Instance), "CopyTo does not copy the elements of the array");
                        break;
                    case 5 when expected.Count > 0:
                        FuzzAssert.Equal(index, array.IndexOf(expected[index]), "IndexOf does not find an element of the array");
                        break;
                    case 6:
                        FuzzAssert.True(array.SequenceEqual(expected, ReferenceEqualityComparer.Instance), "The enumerator does not give the elements of the array");
                        break;
                }

                FuzzAssert.Equal(expected.Count, array.Count, "The array does not have the number of elements that were added");
            }

            FuzzAssert.True(array.SequenceEqual(expected, ReferenceEqualityComparer.Instance), "The array does not have the elements that were added");
        }

        static IEnumerable<TomlArray> GetArrays(TomlNode node)
        {
            switch (node)
            {
                case TomlTable table:
                    return table.SelectMany(property => GetArrays(property.Value));
                case TomlTableArray tables:
                    return tables.SelectMany(GetArrays);
                case TomlArray array:
                    return array.SelectMany(GetArrays).Append(array);
                default:
                    return [];
            }
        }
    }

    // A root inline table writes the same document as a root table
    private static void CheckInlineTable(TomlTable table, Utf8TomlWriterOptions options)
    {
        var inline = new TomlTable(inline: true);
        foreach (var (key, value) in table)
        {
            inline.Add(key, value.DeepClone());
        }

        FuzzAssert.Equal(table.ToTomlString(options), inline.ToTomlString(options), "An inline table and a table write different documents");
    }

    // The values are written like the serializer writes them, and equality is an equivalence relation
    private static void CheckScalars(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16)
            return;

        var integer = BinaryPrimitives.ReadInt64LittleEndian(data);
        var single = BitConverter.Int32BitsToSingle((int)integer);
        var number = BitConverter.Int64BitsToDouble(integer);
        var dec = new decimal((int)integer, (int)(integer >> 32), BinaryPrimitives.ReadInt32LittleEndian(data[8..]), data[12] > 127, (byte)(data[13] % 29));
        TomlValue[] values =
        [
            TomlValue.Create(single),
            TomlValue.Create((double)single),
            TomlValue.Create(number),
            TomlValue.Create(dec),
            TomlValue.Create((double)dec),
            TomlValue.Create((float)dec),
            TomlValue.Create(dec + (dec < 0 ? 1e-28m : -1e-28m)),
            TomlValue.Create(BitConverter.Int16BitsToHalf((short)integer)),
            TomlValue.Create(new Guid(data[..16])),
            TomlValue.Create(new TimeSpan((long)((ulong)integer % (ulong)TimeSpan.TicksPerDay))),
            TomlValue.Create((Int128)integer),
            TomlValue.Create((UInt128)((ulong)integer >> 1)),
            TomlValue.Create((nint)(int)integer),
            TomlValue.Create((DayOfWeek)(int)integer),
            TomlValue.Create(new System.Numerics.Complex(number, single)),
#if NET11_0_OR_GREATER
            TomlValue.Create(BitConverter.Int16BitsToBFloat16((short)integer)),
            TomlValue.Create(System.Numerics.Decimal128.Parse(dec.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)),
            TomlValue.Create(new System.Numerics.Complex<System.Numerics.Decimal64>((System.Numerics.Decimal64)(int)integer, default)),
#endif
        ];

        foreach (var a in values)
        {
            var table = new TomlTable { ["a"] = a.DeepClone() };
            var text = table.ToTomlString();
            var serialized = TomlSerializer.Serialize(table);
            var reloaded = ParseTable(text, "ToTomlString");
            FuzzAssert.True(TomlNode.DeepEquals(ParseTable(serialized, "TomlSerializer.Serialize"), reloaded), $"A node and the serializer write different values: {text} / {serialized}");
            if (a.Value is float or double or decimal)
            {
                FuzzAssert.True(TomlNode.DeepEquals(table, reloaded), $"A float does not read back to an equal value: {text}");
            }

            foreach (var b in values)
            {
                FuzzAssert.Equal(a.Equals(b), b.Equals(a), "The equality is not symmetric");
                if (!a.Equals(b))
                    continue;

                FuzzAssert.Equal(a.GetHashCode(), b.GetHashCode(), "Equal values have different hash codes");
                foreach (var c in values)
                {
                    FuzzAssert.Equal(a.Equals(c), b.Equals(c), "The equality is not transitive");
                }
            }
        }
    }

    private static TomlTable ParseTable(string text, string source)
    {
        try
        {
            return TomlTable.Parse(text);
        }
        catch (TomlException ex)
        {
            throw new FuzzAssertionException($"{source} writes TOML that cannot be read back: {ex.Message}{Environment.NewLine}{FuzzAssert.Format(text)}", ex);
        }
    }

    private static void CheckParents(TomlNode node, TomlTable root)
    {
        FuzzAssert.True(ReferenceEquals(root, node.Root), $"The root of {node.GetPath()} is not the root table");
        FuzzAssert.True(node.GetPath().StartsWith("$", StringComparison.Ordinal), $"The path of a node does not start with $: {node.GetPath()}");

        // The last segment of the path is a TOML key
        if (node.Parent is TomlTable parentTable)
        {
            var key = parentTable.First(pair => ReferenceEquals(pair.Value, node)).Key;
            var segment = node.GetPath()[parentTable.GetPath().Length..];
            var tomlKey = segment is ['.', .. var bareKey] ? bareKey : segment[1..^1];
            var readBack = ParseTable(tomlKey + " = 1", "GetPath");
            FuzzAssert.True(readBack.Count == 1 && readBack.ContainsKey(key), $"The path of a node does not read back to its key: {node.GetPath()}");
        }

        switch (node)
        {
            case TomlTable table:
                foreach (var (_, child) in table)
                {
                    FuzzAssert.True(ReferenceEquals(node, child.Parent), $"The parent of {child.GetPath()} is not its table");
                    CheckParents(child, root);
                }

                break;
            case TomlArray array:
                foreach (var child in array)
                {
                    FuzzAssert.True(ReferenceEquals(node, child.Parent), $"The parent of {child.GetPath()} is not its array");
                    CheckParents(child, root);
                }

                break;
            case TomlTableArray tableArray:
                foreach (var child in tableArray)
                {
                    FuzzAssert.True(ReferenceEquals(node, child.Parent), $"The parent of {child.GetPath()} is not its array of tables");
                    CheckParents(child, root);
                }

                break;
        }
    }

    /// <summary>
    /// Byte 0: the options. Then a document read into members of every floating-point and complex type. A document that
    /// is read must be written, and the written TOML must read back to values that write the same TOML.
    /// </summary>
    [FuzzTarget("toml-numerics")]
    [FuzzSeedSource(nameof(GetNumericsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(NumericsTokens))]
    internal static void Numerics(byte optionsIndex, string toml)
    {
        var options = FuzzReader.Pick(NumericsOptions, optionsIndex);

        NumericsPayload? payload;
        try
        {
            payload = TomlSerializer.Deserialize<NumericsPayload>(toml, options);
        }
        catch (TomlException)
        {
            return;
        }

        FuzzAssert.True(payload is not null, "Deserialize returns null");
        var written = TomlSerializer.Serialize(payload, options);
        NumericsPayload? roundtrip;
        try
        {
            roundtrip = TomlSerializer.Deserialize<NumericsPayload>(written, options);
        }
        catch (TomlException ex)
        {
            FuzzAssert.Fail($"The written TOML cannot be read back: {ex.Message}\n{written}");
            return;
        }

        FuzzAssert.Equal(written, TomlSerializer.Serialize(roundtrip, options), "The written values do not read back to the same values");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumericsSeeds()
    {
        string[] documents =
        [
            "Complex = {Real = 1.5, Imaginary = -2.0}",
            "complex = {real = 1.0, imaginary = 2.0}",
            "[Complex]\nImaginary = 4\nReal = 3",
            "Complex = {Imaginary = 2.0}",
            "Complex = {Real = nan, Imaginary = -inf}",
            "Complex = {REAL = 1.0, imaginary = 2.0}",
            "Complex = {Real = 3.0, Imaginary = 4.0, Magnitude = 5.0, Phase = 0.9}",
            "Complex = {Real = \"a\"}",
            "Complexes = [{Real = 1.0, Imaginary = 2.0}, {Real = 3.0, Imaginary = 4.0}]",
            "NullableComplex = {Real = 1e300, Imaginary = -0.0}",
            "Decimal = 1.25",
            "BFloat16 = 1.5\nDecimal32 = 1.234567\nDecimal64 = -0.1\nDecimal128 = 1234567890123456789012345678901.234",
            "Decimal128 = 1E-400",
            "Decimal128 = 1.000000000000000000000000000000001",
            "Decimal64 = 1_000.000_1",
            "Decimal64 = 0x10",
            "Decimal64 = 1.50",
            "Decimal64 = -nan",
            "Decimal32 = 1e97",
            "Decimal32 = 9.999999e96",
            "BFloat16 = 1e300",
            "ComplexDouble = {Real = 1.5, Imaginary = -2.0}\nComplexHalf = {Real = nan, Imaginary = +inf}",
            "ComplexDecimal128 = {Real = 0.1, Imaginary = 1E-400}\nComplexDecimal64 = {Real = 1.50, Imaginary = -inf}",
        ];

        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText("numerics-" + i.ToString(CultureInfo.InvariantCulture), [(byte)i], documents[i]);
        }
    }

    private sealed class NumericsPayload
    {
        public System.Numerics.Complex Complex { get; set; }

        public System.Numerics.Complex? NullableComplex { get; set; }

        public List<System.Numerics.Complex>? Complexes { get; set; }

        public decimal Decimal { get; set; }
#if NET11_0_OR_GREATER

        public System.Numerics.BFloat16 BFloat16 { get; set; }

        public System.Numerics.Decimal32 Decimal32 { get; set; }

        public System.Numerics.Decimal64? Decimal64 { get; set; }

        public System.Numerics.Decimal128 Decimal128 { get; set; }

        public System.Numerics.Complex<double> ComplexDouble { get; set; }

        public System.Numerics.Complex<Half> ComplexHalf { get; set; }

        public System.Numerics.Complex<System.Numerics.Decimal64> ComplexDecimal64 { get; set; }

        public System.Numerics.Complex<System.Numerics.Decimal128>? ComplexDecimal128 { get; set; }
#endif
    }

    /// <summary>
    /// Bytes 0 and 1: the serializer options. Then the UTF-8 bytes of a document. The overloads of the serializer (string,
    /// stream, UTF-8, <see cref="TomlDocument"/>, TextReader, Try*) accept the same documents and give the same model, which
    /// serializes to TOML that deserializes to the same model, with or without a <see cref="TomlMetadataStore"/>.
    /// </summary>
    [FuzzTarget("toml-deserialize")]
    [FuzzSeedSource(nameof(GetDeserializeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Deserialize(ReadOnlySpan<byte> data)
    {
        var options = ReadSerializerOptions(ref data);
        var bytes = data.ToArray();

        TomlTable? fromStream;
        string? streamError = null;
        try
        {
            using var stream = new MemoryStream(bytes);
            fromStream = TomlSerializer.Deserialize<TomlTable>(stream, options);
            FuzzAssert.True(fromStream is not null, "Deserialize returns null");
        }
        catch (TomlException ex)
        {
            fromStream = null;
            streamError = ex.Message;
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            var fromAsyncStream = TomlSerializer.DeserializeAsync<TomlTable>(stream, options).AsTask().GetAwaiter().GetResult();
            FuzzAssert.True(streamError is null, $"DeserializeAsync accepts a stream that Deserialize rejects: {streamError}");
            FuzzAssert.Equal(Canonicalize(fromStream), Canonicalize(fromAsyncStream), "DeserializeAsync and Deserialize give different models");
        }
        catch (TomlException ex)
        {
            FuzzAssert.True(streamError is not null, $"DeserializeAsync rejects a stream that Deserialize accepts: {ex.Message}");
        }

        try
        {
            var fromUtf8 = TomlSerializer.Deserialize<TomlTable>(bytes.AsSpan(), options);
            FuzzAssert.True(streamError is null, $"Deserialize(ReadOnlySpan<byte>) accepts a document that Deserialize(Stream) rejects: {streamError}");
            FuzzAssert.Equal(Canonicalize(fromStream), Canonicalize(fromUtf8), "Deserialize(ReadOnlySpan<byte>) and Deserialize(Stream) give different models");
        }
        catch (TomlException ex)
        {
            FuzzAssert.True(streamError is not null, $"Deserialize(ReadOnlySpan<byte>) rejects a document that Deserialize(Stream) accepts: {ex.Message}");
        }

        try
        {
            using var document = TomlDocument.Parse(bytes, new TomlDocumentOptions { DuplicateKeyHandling = options.DuplicateKeyHandling });
            var fromDocument = TomlSerializer.Deserialize<TomlTable>(document, options);
            FuzzAssert.True(streamError is null, $"Deserialize(TomlDocument) accepts a document that Deserialize(Stream) rejects: {streamError}");
            FuzzAssert.Equal(Canonicalize(fromStream), Canonicalize(fromDocument), "Deserialize(TomlDocument) and Deserialize(Stream) give different models");
        }
        catch (TomlException ex)
        {
            FuzzAssert.True(streamError is not null, $"Deserialize(TomlDocument) rejects a document that Deserialize(Stream) accepts: {ex.Message}");
        }

        string toml;
        try
        {
            toml = StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            FuzzAssert.True(streamError is not null, "Deserialize accepts a stream that is not valid UTF-8");
            return;
        }

        TomlTable? fromString;
        try
        {
            fromString = TomlSerializer.Deserialize<TomlTable>(toml, options);
        }
        catch (TomlException ex)
        {
            FuzzAssert.True(streamError is not null, $"Deserialize rejects a string whose UTF-8 stream it accepts: {ex.Message}");
            FuzzAssert.False(TomlSerializer.TryDeserialize<TomlTable>(toml, out _, options), "TryDeserialize accepts a string that Deserialize rejects");
            using var reader = new StringReader(toml);
            FuzzAssert.False(TomlSerializer.TryDeserialize<TomlTable>(reader, out _, options), "TryDeserialize (TextReader) accepts a string that Deserialize rejects");
            CheckDictionaryTarget(toml, options, expected: null);

            // Keeping the last value of a duplicate key only makes more documents valid
            if (options.DuplicateKeyHandling is not TomlDuplicateKeyHandling.Error)
            {
                FuzzAssert.False(TomlSerializer.TryDeserialize<TomlTable>(toml, out _), "DuplicateKeyHandling.LastWins rejects a document that DuplicateKeyHandling.Error accepts");
            }

            return;
        }

        FuzzAssert.True(streamError is null, $"Deserialize accepts a string whose UTF-8 stream it rejects: {streamError}");
        FuzzAssert.True(fromString is not null && fromStream is not null, "Deserialize returns null");
        FuzzAssert.True(TomlSerializer.TryDeserialize<TomlTable>(toml, out var tried, options), "TryDeserialize rejects a string that Deserialize accepts");

        var expected = Canonicalize(fromString);
        FuzzAssert.Equal(expected, Canonicalize(fromStream), "The string and stream overloads give different models");
        FuzzAssert.Equal(expected, Canonicalize(tried), "TryDeserialize and Deserialize give different models");
        using (var reader = new StringReader(toml))
        {
            FuzzAssert.True(TomlSerializer.TryDeserialize<TomlTable>(reader, out var triedFromReader, options), "TryDeserialize (TextReader) rejects a string that Deserialize accepts");
            FuzzAssert.Equal(expected, Canonicalize(triedFromReader), "TryDeserialize (TextReader) and Deserialize give different models");
        }

        CheckDictionaryTarget(toml, options, expected);
        if (options.DuplicateKeyHandling is not TomlDuplicateKeyHandling.Error && TomlSerializer.TryDeserialize<TomlTable>(toml, out var withoutDuplicates))
        {
            FuzzAssert.Equal(Canonicalize(withoutDuplicates), expected, "DuplicateKeyHandling.LastWins changes the model of a document without duplicate keys");
        }

        // DottedKeyHandling.Expand writes a key containing '.' as a dotted path, which is read back as nested tables
        var roundTrips = options.DottedKeyHandling is TomlDottedKeyHandling.Literal || !HasDottedKey(fromString);
        string serialized;
        try
        {
            serialized = TomlSerializer.Serialize(fromString, options);
        }
        catch (TomlException) when (!roundTrips)
        {
            return;
        }

        FuzzAssert.Equal(serialized, Encoding.UTF8.GetString(TomlSerializer.SerializeToUtf8Bytes(fromString, options)), "SerializeToUtf8Bytes and Serialize write different texts");

        TomlTable? reloaded;
        try
        {
            // The serializer never writes a key twice
            reloaded = TomlSerializer.Deserialize<TomlTable>(serialized, options with { DuplicateKeyHandling = TomlDuplicateKeyHandling.Error });
        }
        catch (TomlException) when (!roundTrips)
        {
            return;
        }
        catch (TomlException ex)
        {
            throw new FuzzAssertionException($"The serialized model cannot be deserialized: {FuzzAssert.Format(serialized)}", ex);
        }

        if (!roundTrips)
            return;

        // TableArrayStyle.InlineArrayOfTables writes an array of tables as a static array of inline tables, which is read
        // back as a TomlArray: the TOML value is the same, but not the model. An array of tables that contains another one
        // is written with headers, until a round trip turns the inner one into a TomlArray, so the text is only stable
        // after a round trip per nesting level.
        if (options.TableArrayStyle is TomlTableArrayStyle.InlineArrayOfTables)
        {
            var value = Canonicalize(fromString, tableArraysAsArrays: true);
            for (var i = 0; ; i++)
            {
                FuzzAssert.Equal(value, Canonicalize(reloaded, tableArraysAsArrays: true), $"The serialized model deserializes to a different value: {FuzzAssert.Format(serialized)}");
                var next = TomlSerializer.Serialize(reloaded, options);
                if (next == serialized)
                    break;

                FuzzAssert.True(i < 70, $"Serializing the reloaded model does not converge: {FuzzAssert.Format(serialized)}");
                serialized = next;
                reloaded = TomlSerializer.Deserialize<TomlTable>(serialized, options);
            }

            CheckMetadataStore(toml, options, expected);
            return;
        }

        FuzzAssert.Equal(expected, Canonicalize(reloaded), $"The serialized model deserializes to a different model: {FuzzAssert.Format(serialized)}");
        FuzzAssert.Equal(serialized, TomlSerializer.Serialize(reloaded, options), "Serializing the reloaded model gives a different text");
        CheckMetadataStore(toml, options, expected);
    }

    // A metadata store writes back the comments and the blank lines of the document, and the headers it needs for them,
    // without changing the values: the written document reads back to the same model. The style a value takes from the
    // metadata can fall back to another one the first time, such as a literal string with a tab, so the text is only
    // stable after a few round trips, and it must not grow, such as an indentation added again at each round trip.
    // With TableArrayStyle.InlineArrayOfTables, the round trips turn the arrays of tables into TomlArray, one nesting
    // level at a time: only the TOML value is kept, and the text takes a round trip per nesting level to be stable.
    private static void CheckMetadataStore(string toml, TomlSerializerOptions options, string expected)
    {
        var inlineArraysOfTables = options.TableArrayStyle is TomlTableArrayStyle.InlineArrayOfTables;
        var metadataOptions = options with { MetadataStore = new TomlMetadataStore(), DuplicateKeyHandling = TomlDuplicateKeyHandling.Error };
        var model = TomlSerializer.Deserialize<TomlTable>(toml, options with { MetadataStore = metadataOptions.MetadataStore });
        FuzzAssert.Equal(expected, Canonicalize(model), "A metadata store changes the deserialized model");
        if (inlineArraysOfTables)
        {
            expected = Canonicalize(model, tableArraysAsArrays: true);
        }

        var serialized = TomlSerializer.Serialize(model, metadataOptions);
        for (var i = 0; ; i++)
        {
            TomlTable? reloaded;
            try
            {
                // The serializer never writes a key twice
                reloaded = TomlSerializer.Deserialize<TomlTable>(serialized, metadataOptions);
            }
            catch (TomlException ex)
            {
                throw new FuzzAssertionException($"The model serialized with a metadata store cannot be deserialized: {FuzzAssert.Format(serialized)}", ex);
            }

            FuzzAssert.Equal(expected, Canonicalize(reloaded, inlineArraysOfTables), $"The model serialized with a metadata store deserializes to a different model: {FuzzAssert.Format(serialized)}");
            var next = TomlSerializer.Serialize(reloaded, metadataOptions);
            if (next == serialized)
                break;

            FuzzAssert.True(i < (inlineArraysOfTables ? 70 : 3), $"Serializing the reloaded model with a metadata store does not converge: {FuzzAssert.Format(serialized)} / {FuzzAssert.Format(next)}");
            serialized = next;
        }
    }

    private static TomlSerializerOptions ReadSerializerOptions(ref ReadOnlySpan<byte> data)
    {
        var flags = FuzzReader.ReadByte(ref data);
        var styles = FuzzReader.ReadByte(ref data);
        return new TomlSerializerOptions
        {
            DuplicateKeyHandling = (flags & 1) != 0 ? TomlDuplicateKeyHandling.LastWins : TomlDuplicateKeyHandling.Error,
            DottedKeyHandling = (flags & 2) != 0 ? TomlDottedKeyHandling.Expand : TomlDottedKeyHandling.Literal,
            MappingOrder = (TomlMappingOrderPolicy)((flags >> 2) & 3),
            WriteIndented = (flags & 16) != 0,
            IndentSize = (flags & 32) != 0 ? 1 : 4,
            NewLine = (flags & 64) != 0 ? TomlNewLineKind.CrLf : TomlNewLineKind.Lf,
            TableArrayStyle = (flags & 128) != 0 ? TomlTableArrayStyle.InlineArrayOfTables : TomlTableArrayStyle.Headers,
            InlineTablePolicy = (TomlInlineTablePolicy)((styles & 3) % 3),
            StringStylePreferences = new TomlStringStylePreferences
            {
                DefaultStyle = (TomlStringStyle)((styles >> 2) & 3),
                PreferLiteralWhenNoEscapes = (styles & 16) != 0,
                AllowHexEscapes = (styles & 32) != 0,
            },
        };
    }

    private static bool HasDottedKey(TomlNode? value) => value switch
    {
        TomlTable table => table.Any(entry => entry.Key.Contains('.', StringComparison.Ordinal) || HasDottedKey(entry.Value)),
        TomlTableArray tableArray => tableArray.Any(HasDottedKey),
        TomlArray array => array.Any(HasDottedKey),
        _ => false,
    };

    private static void CheckDictionaryTarget(string toml, TomlSerializerOptions options, string? expected)
    {
        Dictionary<string, object>? dictionary;
        try
        {
            dictionary = TomlSerializer.Deserialize<Dictionary<string, object>>(toml, options);
        }
        catch (TomlException ex)
        {
            FuzzAssert.True(expected is null, $"Deserialize<Dictionary<string, object>> rejects a document that Deserialize<TomlTable> accepts: {ex.Message}");
            return;
        }

        FuzzAssert.True(expected is not null, "Deserialize<Dictionary<string, object>> accepts a document that Deserialize<TomlTable> rejects");
        FuzzAssert.Equal(expected, Canonicalize(dictionary), "Deserialize<Dictionary<string, object>> and Deserialize<TomlTable> give different models");
    }

    /// <summary>
    /// The <see cref="TomlReader"/> of a string, of a <see cref="TextReader"/> and of UTF-8 bytes read the same tokens, the
    /// getters only throw <see cref="TomlException"/>, and <see cref="TomlReader.Skip"/> moves to the token after the end of
    /// the current value.
    /// </summary>
    [FuzzTarget("toml-reader")]
    [FuzzSeedSource(nameof(GetDocumentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Reader(byte flags, string toml)
    {
        var options = new TomlSerializerOptions { DuplicateKeyHandling = (flags & 1) != 0 ? TomlDuplicateKeyHandling.LastWins : TomlDuplicateKeyHandling.Error };

        var tokens = ReadTokens(() => TomlReader.Create(toml, options), toml.Length);
        var expected = string.Join('\n', tokens.Select(token => token.Text));
        using (var textReader = new StringReader(toml))
        {
            var tokensFromReader = ReadTokens(() => TomlReader.Create(textReader, options), toml.Length);
            FuzzAssert.Equal(expected, string.Join('\n', tokensFromReader.Select(token => token.Text)), "The TextReader overload reads different tokens");
        }

        if (!HasUnpairedSurrogate(toml))
        {
            var utf8 = Encoding.UTF8.GetBytes(toml);
            var tokensFromUtf8 = ReadTokens(() => TomlReader.Create(utf8, options), toml.Length);
            FuzzAssert.Equal(expected, string.Join('\n', tokensFromUtf8.Select(token => token.Text)), "The UTF-8 overload reads different tokens");
        }

        if (tokens.Count == 0 || tokens[^1].Type is null)
            return;

        // Skip the values selected by the flags, and check that the reader lands on the token after their end
        var reader = TomlReader.Create(toml, options);
        var index = -1;
        var step = 0;
        while (true)
        {
            var skip = index >= 0 && (step++ % 4) == (flags >> 1) % 4;
            if (skip)
            {
                var end = GetValueEnd(tokens, index);
                reader.Skip();
                index = end + 1;
            }
            else
            {
                index++;
                if (!reader.Read())
                {
                    FuzzAssert.Equal(tokens.Count, index, "Read returns false before the last token");
                    break;
                }
            }

            if (index >= tokens.Count)
            {
                FuzzAssert.False(reader.Read(), "The reader reads more tokens than the first pass");
                break;
            }

            FuzzAssert.Equal(tokens[index].Type, reader.TokenType, $"The reader lands on a different token at {index}");
            FuzzAssert.Equal(tokens[index].Span, FormatSpan(reader.CurrentSpan), $"The reader lands on a token with a different span at {index}");
        }
    }

    private static int GetValueEnd(List<ReaderToken> tokens, int index)
    {
        if (tokens[index].Type is not (TomlTokenType.StartArray or TomlTokenType.StartTable))
            return index;

        var depth = 0;
        for (var i = index; i < tokens.Count; i++)
        {
            if (tokens[i].Type is TomlTokenType.StartArray or TomlTokenType.StartTable)
            {
                depth++;
            }
            else if (tokens[i].Type is TomlTokenType.EndArray or TomlTokenType.EndTable)
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return tokens.Count - 1;
    }

    // The reader parses the document when it is created, so an invalid document throws from Create
    private static List<ReaderToken> ReadTokens(Func<TomlReader> createReader, int length)
    {
        var tokens = new List<ReaderToken>();
        TomlReader reader;
        try
        {
            reader = createReader();
        }
        catch (TomlException ex)
        {
            // A null type marks the error, which ends the tokens
            tokens.Add(new ReaderToken(Type: null, Span: null, "<error> " + ex.Message));
            return tokens;
        }

        var depth = 0;
        while (true)
        {
            try
            {
                if (!reader.Read())
                    break;
            }
            catch (TomlException ex)
            {
                tokens.Add(new ReaderToken(Type: null, Span: null, "<error> " + ex.Message));
                break;
            }

            FuzzAssert.True(tokens.Count <= (4 * length) + 16, "The reader does not make progress");

            var type = reader.TokenType;
            depth += type switch
            {
                TomlTokenType.StartArray or TomlTokenType.StartTable => 1,
                TomlTokenType.EndArray or TomlTokenType.EndTable => -1,
                _ => 0,
            };
            FuzzAssert.True(depth >= 0, "The reader ends more containers than it starts");

            var span = FormatSpan(reader.CurrentSpan);
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"{type} {span} inline={reader.IsInlineContainer}");
            if (type is TomlTokenType.PropertyName)
            {
                var name = reader.PropertyName;
                FuzzAssert.True(name is not null, "The PropertyName token has no name");
                FuzzAssert.True(reader.PropertyNameEquals(name), "PropertyNameEquals returns false for the PropertyName");
                FuzzAssert.False(reader.PropertyNameEquals(name + "\0"), "PropertyNameEquals returns true for another name");
                FuzzAssert.True(reader.TryGetPropertyNameHash(out _), "TryGetPropertyNameHash returns false for a PropertyName token");
                text.Append(' ').Append(FuzzText.Escape(name));
            }
            else
            {
                FuzzAssert.True(reader.PropertyName is null, $"The {type} token has a property name");
                FuzzAssert.False(reader.TryGetPropertyNameHash(out _), $"TryGetPropertyNameHash returns true for a {type} token");
            }

            // The getters throw a TomlException for another token type. The document is valid once the reader is created,
            // so they succeed for their token type, except GetDecimal for a float out of the range of decimal (inf, nan, 1e300).
            var isNumber = type is TomlTokenType.Integer or TomlTokenType.Float;
            AppendGetter(text, nameof(reader.GetString), type is TomlTokenType.String, () => FuzzText.Escape(reader.GetString()));
            AppendGetter(text, nameof(reader.GetInt64), type is TomlTokenType.Integer, () => reader.GetInt64().ToString(CultureInfo.InvariantCulture));
            AppendGetter(text, nameof(reader.GetDouble), isNumber, () => reader.GetDouble().ToString("R", CultureInfo.InvariantCulture));
            AppendGetter(text, nameof(reader.GetDecimal), type is TomlTokenType.Integer, () => reader.GetDecimal().ToString(CultureInfo.InvariantCulture), canFail: type is TomlTokenType.Float);
            AppendGetter(text, nameof(reader.GetBoolean), type is TomlTokenType.Boolean, () => reader.GetBoolean() ? "true" : "false");
            AppendGetter(text, nameof(reader.GetTomlDateTime), type is TomlTokenType.DateTime, () => reader.GetTomlDateTime().ToString());
            AppendGetter(text, nameof(reader.GetRawText), reader.CurrentSpan is not null, () => FuzzText.Escape(reader.GetRawText()));
            tokens.Add(new ReaderToken(type, span, text.ToString()));
        }

        return tokens;
    }

    private static void AppendGetter(StringBuilder text, string name, bool succeeds, Func<string> getter, bool canFail = false)
    {
        text.Append(" | ");
        try
        {
            text.Append(getter());
            FuzzAssert.True(succeeds || canFail, $"{name} succeeds for the token {text}");
        }
        catch (TomlException ex)
        {
            FuzzAssert.False(succeeds, $"{name} throws for the token {text}: {ex.Message}");
            text.Append("<error>");
        }
    }

    private static string? FormatSpan(TomlSourceSpan? span)
        => span is { } value ? FormattableString.Invariant($"{value.Start.Offset}{value.Start}..{value.End.Offset}{value.End}") : null;

    /// <summary>
    /// <see cref="TomlDocument"/>, the serializer and <see cref="Utf8TomlReader"/> accept exactly the documents that the
    /// independent implementation accepts with TOML 1.1, and <see cref="TomlDocument"/> gives the same values.
    /// </summary>
    [FuzzTarget("toml-differential")]
    [FuzzSeedSource(nameof(GetDifferentialSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Differential(string toml)
    {
        var tree = LanguageToml.TomlSyntaxTree.ParseText(toml, LanguageTomlOptions);
        var oracleDiagnostics = tree.GetDiagnostics();

        // The nesting limits differ (128 for the oracle, a depth of 64 for this library), and both are by design
        if (oracleDiagnostics.Any(diagnostic => diagnostic.Id is "TOML0012"))
            return;

        var expected = oracleDiagnostics.Length == 0;
        string FormatOracle() => string.Join(" | ", oracleDiagnostics.Select(d => d.Id + " " + d.Message));

        TomlDocument? document = null;
        try
        {
            document = TomlDocument.Parse(toml);
            FuzzAssert.True(expected, $"TomlDocument: expected an error: {FormatOracle()}");
        }
        catch (TomlException ex) when (IsLimitError(ex.Message))
        {
            return;
        }
        catch (TomlException ex)
        {
            FuzzAssert.False(expected, $"TomlDocument: unexpected error {ex.Message}");
        }

        using (document)
        {
            // The reader only checks the syntax: it accepts every valid document, and some invalid ones
            if (!HasUnpairedSurrogate(toml))
            {
                var utf8 = Encoding.UTF8.GetBytes(toml);
                var reader = new Utf8TomlReader(utf8);
                var readerError = ReadUtf8Block(ref reader, utf8, offset: 0, [], (2 * utf8.Length) + 16);
                FuzzAssert.True(readerError is null || !expected, $"Utf8TomlReader: unexpected error {readerError}");

                try
                {
                    _ = TomlSerializer.Deserialize<TomlTable>(utf8.AsSpan());
                    FuzzAssert.True(expected, $"Deserialize(ReadOnlySpan<byte>): expected an error: {FormatOracle()}");
                }
                catch (TomlException ex) when (!IsLimitError(ex.Message))
                {
                    FuzzAssert.False(expected, $"Deserialize(ReadOnlySpan<byte>): unexpected error {ex.Message}");
                }
            }

            try
            {
                _ = TomlSerializer.Deserialize<TomlTable>(toml);
                FuzzAssert.True(expected, $"Deserialize: expected an error: {FormatOracle()}");
            }
            catch (TomlException ex) when (!IsLimitError(ex.Message))
            {
                FuzzAssert.False(expected, $"Deserialize: unexpected error {ex.Message}");
            }

            if (document is not null)
            {
                CompareValues(tree.GetRoot(), document.RootElement, areNewLinesNormalized: false);

                // Without the new lines that only the oracle normalizes, the strings are the same
                if (toml.Contains("\r\n", StringComparison.Ordinal))
                {
                    using var normalized = TomlDocument.Parse(toml.Replace("\r\n", "\n", StringComparison.Ordinal));
                    CompareValues(tree.GetRoot(), normalized.RootElement, areNewLinesNormalized: true);
                }
            }
        }
    }

    // The values of the key/value pairs that are not in an array of tables or in an array
    private static void CompareValues(LanguageToml.TomlDocumentSyntax oracle, TomlElement root, bool areNewLinesNormalized)
    {
        foreach (var pair in oracle.GetKeyValues())
        {
            var element = root;
            var found = true;
            foreach (var name in pair.Names)
            {
                if (element.ValueKind is not TomlValueKind.Table)
                {
                    found = false;
                    break;
                }

                FuzzAssert.True(element.TryGetProperty(name, out element), $"TomlDocument has no key {pair}");
            }

            if (!found)
                continue;

            var message = $"TomlDocument and the oracle give different values for {pair}";
            switch (pair.Value)
            {
                case LanguageToml.TomlStringSyntax value:
                {
                    // TOML lets a parser normalize the new lines of a multi-line string: the oracle writes \n, TomlDocument keeps
                    // the new lines of the document, like the previous versions of the library. A carriage return that is not part
                    // of a new line is an escape, kept by both, which can precede a new line.
                    var actual = element.ValueKind is TomlValueKind.String ? element.GetString() : null;
                    if (value.IsMultiLine && actual is not null && !areNewLinesNormalized)
                    {
                        FuzzAssert.Equal(value.Value.Replace("\r", "", StringComparison.Ordinal), actual.Replace("\r", "", StringComparison.Ordinal), message);
                    }
                    else
                    {
                        FuzzAssert.Equal(value.Value, actual, message);
                    }

                    break;
                }
                case LanguageToml.TomlIntegerSyntax value:
                    FuzzAssert.True(element.TryGetInt64(out var integer) && integer == value.Value, message);
                    break;
                case LanguageToml.TomlFloatSyntax value:
                    FuzzAssert.Equal(TomlValueKind.Float, element.ValueKind, message);
                    AssertSameDouble(value.Value, element.GetDouble(), message);
                    break;
                case LanguageToml.TomlBooleanSyntax value:
                    FuzzAssert.True(element.ValueKind is TomlValueKind.Boolean && element.GetBoolean() == value.Value, message);
                    break;
                case LanguageToml.TomlDateTimeSyntax value:
                    FuzzAssert.True(element.TryGetTomlDateTime(out var dateTime), message);
                    FuzzAssert.True(IsSameDateTime(value.Value, dateTime), $"{message}: {dateTime}");
                    break;
                case LanguageToml.TomlArraySyntax:
                    FuzzAssert.True(element.ValueKind is TomlValueKind.Array && !element.IsArrayOfTables, message);
                    break;
                case LanguageToml.TomlInlineTableSyntax:
                    FuzzAssert.True(element.ValueKind is TomlValueKind.Table && element.IsInlineTable, message);
                    break;
            }
        }
    }

    // The values are compared to the second: the implementations do not keep the same fraction digits
    private static bool IsSameDateTime(object oracle, TomlDateTime value) => oracle switch
    {
        DateTimeOffset offset => value.Kind is TomlDateTimeKind.OffsetDateTimeByZ or TomlDateTimeKind.OffsetDateTimeByNumber && offset.Offset == value.DateTime.Offset && offset.Ticks / TimeSpan.TicksPerSecond == value.DateTime.Ticks / TimeSpan.TicksPerSecond,
        DateTime dateTime => value.Kind is TomlDateTimeKind.LocalDateTime && dateTime.Ticks / TimeSpan.TicksPerSecond == value.DateTime.Ticks / TimeSpan.TicksPerSecond,
        DateOnly date => value.Kind is TomlDateTimeKind.LocalDate && date == DateOnly.FromDateTime(value.DateTime.DateTime),
        TimeOnly time => value.Kind is TomlDateTimeKind.LocalTime && time.Ticks / TimeSpan.TicksPerSecond == value.DateTime.TimeOfDay.Ticks / TimeSpan.TicksPerSecond,
        _ => false,
    };

    // The limits of the library, which are by design: the nesting depth, and the dates and times that .NET cannot represent, such
    // as an offset further from UTC than ±14:00
    private static bool IsLimitError(string message)
        => message.Contains("maximum depth of", StringComparison.Ordinal) || message.Contains("nested too deeply", StringComparison.Ordinal) ||
           message.Contains("is valid TOML but cannot be represented", StringComparison.Ordinal);

    private static string Canonicalize(object? value, bool tableArraysAsArrays = false)
    {
        var builder = new StringBuilder();
        Canonicalize(value, builder, tableArraysAsArrays);
        return builder.ToString();
    }

    private static void Canonicalize(object? value, StringBuilder builder, bool tableArraysAsArrays)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                break;
            case TomlValue node:
                Canonicalize(node.Value, builder, tableArraysAsArrays);
                break;
            case TomlTable table:
                CanonicalizeTable(table.Select(entry => KeyValuePair.Create(entry.Key, (object?)entry.Value)), builder, tableArraysAsArrays);
                break;
            case IDictionary<string, object> table:
                CanonicalizeTable(table.Select(entry => KeyValuePair.Create(entry.Key, (object?)entry.Value)), builder, tableArraysAsArrays);
                break;
            case TomlTableArray tableArray:
                builder.Append(tableArraysAsArrays ? "[" : "[[");
                foreach (var item in tableArray)
                {
                    Canonicalize(item, builder, tableArraysAsArrays);
                    builder.Append(',');
                }

                builder.Append(tableArraysAsArrays ? "]" : "]]");
                break;
            case TomlArray array:
                builder.Append('[');
                foreach (var item in array)
                {
                    Canonicalize(item, builder, tableArraysAsArrays);
                    builder.Append(',');
                }

                builder.Append(']');
                break;
            case string text:
                builder.Append(FuzzText.Escape(text));
                break;
            case double number:
                builder.Append("float:").Append(number.ToString("R", CultureInfo.InvariantCulture));
                break;
            case long number:
                builder.Append("integer:").Append(number.ToString(CultureInfo.InvariantCulture));
                break;
            case bool boolean:
                builder.Append(boolean ? "true" : "false");
                break;
            case TomlDateTime dateTime:
                builder.Append(CultureInfo.InvariantCulture, $"{dateTime.Kind}:{dateTime}");
                break;
            default:
                builder.Append(value.GetType().FullName).Append(':').Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static void CanonicalizeTable(IEnumerable<KeyValuePair<string, object?>> entries, StringBuilder builder, bool tableArraysAsArrays)
    {
        builder.Append('{');
        foreach (var (key, item) in entries.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            builder.Append(FuzzText.Escape(key)).Append(':');
            Canonicalize(item, builder, tableArraysAsArrays);
            builder.Append(',');
        }

        builder.Append('}');
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(byte[] prefix) => GetSeeds(_ => prefix);

    // The option bytes vary from a seed to the next, so that the seeds cover every option
    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(Func<int, byte[]> getPrefix)
    {
        using var document = FuzzResources.ReadJson(typeof(TomlFuzzTargets).Assembly, "toml-test.cases.json");
        var index = 0;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var prefix = getPrefix(index++);
            var name = item.GetProperty("name").GetString()!;
            if (item.TryGetProperty("toml", out var text))
            {
                yield return FuzzSeed.FromText(name, prefix, text.GetString()!);
            }
            else
            {
                // Not valid UTF-8: the raw bytes reach the stream overload as they are
                yield return (name, [.. prefix, .. Convert.FromBase64String(item.GetProperty("tomlBase64").GetString()!)]);
            }
        }

        // Tables whose number of keys is around the limit from which the keys are in a hash table
        foreach (var count in (int[])[16, 17, 40])
        {
            var pairs = Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"k{i:00}-{i:00}k = {i}")).ToArray();
            var inlineTable = "{ " + string.Join(", ", pairs) + " }";
            yield return FuzzSeed.FromText($"table-{count}", getPrefix(index++), "[t]\n" + string.Join('\n', pairs) + "\n[u]\n\"k01\\x2D01k\" = 1\n");
            yield return FuzzSeed.FromText($"inline-table-{count}", getPrefix(index++), $"a = [{inlineTable}, 1, [2, [3]], []]\n");
            yield return FuzzSeed.FromText($"replaced-table-{count}", getPrefix(index++), $"t = {inlineTable}\nt = {inlineTable}\n");
        }
    }

    private sealed record ReaderToken(TomlTokenType? Type, string? Span, string Text);

    // The text of a document without its byte order mark, and the offset of each line
    private sealed class DocumentText
    {
        public DocumentText(string text)
        {
            Text = text;
            Content = text.StartsWith("\uFEFF", StringComparison.Ordinal) ? text[1..] : text;
            var starts = new List<int> { 0 };
            for (var i = 0; i < Content.Length; i++)
            {
                if (Content[i] == '\n')
                {
                    starts.Add(i + 1);
                }
            }

            LineStarts = [.. starts];
        }

        public string Text { get; }

        public string Content { get; }

        public int[] LineStarts { get; }

        public int GetLine(int offset)
        {
            var line = Array.BinarySearch(LineStarts, offset);
            return line >= 0 ? line : ~line - 1;
        }
    }
}
