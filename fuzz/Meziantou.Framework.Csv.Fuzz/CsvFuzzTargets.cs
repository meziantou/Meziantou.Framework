using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meziantou.Framework.Csv.Internals;
using Meziantou.Framework.Csv.Serialization;
using Meziantou.Framework.Csv.Serialization.Internals;
using Meziantou.Framework.Csv.Serialization.Metadata;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Csv.Fuzz;

/// <summary>
/// <see cref="CsvReader"/> and <see cref="Utf8CsvReader"/> read any data without throwing, and return the same records whatever the SIMD path, the
/// size of the buffer and the number of elements each read of the source returns, as a character-by-character reference parser. What the writers
/// write reads back as the rows they were given, and is what a reference escaper writes, with every quote mode and buffer size. What the serializer writes reads back as the records it was given, with the generated metadata and
/// with the reflection-based metadata, and both read any data the same way. The bad data and deserialization error handlers report the errors that throw
/// without them, and accepting or ignoring every error reads what the lenient modes read.
/// </summary>
public static partial class CsvFuzzTargets
{
    // U+0000 is the value of the code units from U+8000 once narrowed by the SIMD path: as a separator or a quote, it must not match them
    private static readonly char[] ReaderSeparators = [',', ';', '\t', ' ', '\0', '"', '\n', (char)0xD800];

    private static readonly char?[] ReaderQuotes = ['"', '\'', null, ',', '\r', '\0', 'a', (char)0xDC00];

    // Characters the writer can separate values with and quote them with: a separator is never a quote, nor a line terminator
    private static readonly char[] WriterSeparators = [',', ';', '\t', '|', ' ', 'a', '\0', (char)0xD800];

    private static readonly char?[] WriterQuotes = ['"', '\'', null, (char)0xDC00];

    // The characters of the dialects with comments: the comment character, the separator, the quote and the prefix of the formulas can be the same
    private static readonly char[] CommentSeparators = [',', '\'', ';', '#'];

    private static readonly char?[] CommentCharacters = ['#', '\'', '-', '1', '=', 'a', ',', null];

    private static readonly char?[] CommentQuotes = ['"', '\'', null, '#'];

    private static readonly string[] CommentEndOfLines = ["\n", "\r\n", "'\n", "|"];

    private static readonly string[] EndOfLines = ["\n", "\r\n", "\r", "\r\n"];

    private static readonly int[] VectorSizes = [0, 16, 32, 64];

    // Shared, so that the reflection-based metadata is discovered once
    private static readonly CsvSerializerOptions SmallBufferSerializerOptions = new() { BufferSize = 16 };

    private static readonly FuzzCsvContext SmallBufferCsvContext = new(new CsvSerializerOptions { BufferSize = 16 });

    // Shared for the same reason: the handler reports the errors to the state of the current deserialization
    private static readonly CsvSerializerOptions ErrorHandlerSerializerOptions = new() { DeserializationErrorHandler = OnDeserializationError };

    private static readonly FuzzCsvContext ErrorHandlerCsvContext = new(new CsvSerializerOptions { DeserializationErrorHandler = OnDeserializationError });

    // Shared for the same reason: the strings of the values up to 8 characters come from a pool
    private static readonly CsvSerializerOptions PooledSerializerOptions = new() { PoolStrings = true, MaxPooledStringLength = 8 };

    private static readonly FuzzCsvContext PooledCsvContext = new(new CsvSerializerOptions { PoolStrings = true, MaxPooledStringLength = 8 });

    [ThreadStatic]
    private static DeserializeErrorState? s_deserializeErrorState;

    private static readonly string[] Tokens = [",", ";", "\t", "|", "\"", "\"\"", "'", "\r", "\n", "\r\n", ",\"", "\",", "\"\r\n", "\uFEFF", "\u8000", "\uFF0C", "\u0100", "😀", "é", "true", "1.5", "2026-11-21", "First", "Text,Number,Ratio,Kind,Date,Flag,bytes"];

    private static readonly string[] DetectSeparatorTokens = ["#", "# a,b\n"];

    private static readonly string[] RoundTripTokens = ["=", "+", "-", "@", "=1+1"];

    private static readonly string[] WriterTokens = ["=", "+", "-", "@", "\t", "=1+1"];

    private static readonly string[] WriterCommentTokens = ["#", "=", "+", "-", "@", "\t", "=1+1"];

    private static readonly string[] SerializerMetadataTokens = ["#", "A", "1"];

    private static readonly string[] ParseIso8601Tokens = ["-", ":", "T", "Z", ".", "+", "2024", "02", "29", "23", "59", "0000000", "+02:00", "+14:00", "0001-01-01", "9999-12-31"];

    private static readonly string[] ParseDecimalTokens = ["-", ".", "0", "9", "00", "1.50", "123456789", "999999999999999999", " ", ",", "+", "e"];

    private static readonly string[] ParseNumbersTokens = ["-", ".", "0", "9", "00", "1.5", "999999999", "2147483648", "999999999999999", "9223372036854775808", " ", ",", "+", "e", "E", "NaN"];

    private static readonly string[] ParseFloatingPointTokens = ["-", "+", ".", "0", "9", "e", "E", "e-", "e+", "22", "23", "2048", "65504", "16777216", "9007199254740992", "0.1", "NaN", "Infinity", " ", ","];

    private static readonly string[] HeaderLookupTokens = [",", "Id", "Name", "id", "NAME", "é"];

    /// <summary>
    /// <c>dialect, chunks, text</c>: <c>dialect</c> picks the separator (bits 0-2), the quote (bits 3-5), and whether the first row is a header
    /// (bit 6), and whether <c>#</c> starts comment lines (bit 7); <c>chunks</c> gives the size of the buffer and the number of elements each read returns,
    /// bit 6 changes the maximum length of the pooled strings, and bit 7 pools the strings of the values. Every SIMD path, a <see cref="TextReader"/> read
    /// in chunks, a stream decoded to UTF-16, and the UTF-8 reader over a stream read in chunks give the same records, read synchronously or
    /// asynchronously (the reads of the chunks complete asynchronously), and with and without pooling the strings. Without a header row, they are the
    /// records of the reference parser.
    /// </summary>
    [FuzzTarget("csv-reader", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetReaderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "ReadUtf16 and ReadUtf8 dispose the readers")]
    internal static void Reader(byte dialect, byte chunks, string text)
    {
        var separator = ReaderSeparators[dialect & 0x07];
        var quote = ReaderQuotes[(dialect >> 3) & 0x07];
        var hasHeaderRow = (dialect & 0x40) != 0;
        char? comment = (dialect & 0x80) != 0 ? '#' : null;
        var poolStrings = (chunks & 0x80) != 0;
        var options = new CsvReaderOptions { Separator = separator, Quote = quote, HasHeaderRow = hasHeaderRow, CommentCharacter = comment, BufferSize = 1 + (chunks % 17), PoolStrings = poolStrings };
        if ((chunks & 0x40) != 0)
        {
            // The longest pooled strings: 1024 characters, the maximum, or a few characters
            options = options with { MaxPooledStringLength = (chunks & 0x01) == 0 ? 1024 : 1 + ((chunks >> 1) & 0x07) };
        }


        if (separator is '\r' or '\n' || quote is '\r' or '\n' || quote == separator)
        {
            try
            {
                using var reader = CsvReader.CreateFromString(text, options);
                FuzzAssert.Fail("The reader accepts invalid options");
            }
            catch (ArgumentException)
            {
            }

            return;
        }

        var expected = ReadUtf16(CsvReader.CreateFromString(text, options));
        var expectedPositions = ReadPositions(text, options with { VectorSize = 0 });
        foreach (var vectorSize in VectorSizes)
        {
            FuzzAssert.Equal(expected, ReadUtf16(CsvReader.CreateFromString(text, options with { VectorSize = vectorSize })), "A SIMD path reads different records; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
            FuzzAssert.Equal(expectedPositions, ReadPositions(text, options with { VectorSize = vectorSize }), "A SIMD path gives different line numbers or positions; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
        }

        FuzzAssert.Equal(expected, ReadUtf16(CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), options)), "Reading the text in chunks gives different records");
        FuzzAssert.Equal(expected, ReadUtf16(CsvReader.CreateFromString(text, options), async: true), "Reading the text asynchronously gives different records");
        FuzzAssert.Equal(expected, ReadUtf16(CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), options), async: true), "Reading the text in chunks asynchronously gives different records");

        // A pooled string is the value of the field, not the value of a previous field with the same length or hash
        if (poolStrings)
        {
            FuzzAssert.Equal(ReadUtf16(CsvReader.CreateFromString(text, options with { PoolStrings = false })), expected, "Pooling the strings gives different records");
        }

        if (!hasHeaderRow)
        {
            var referenceText = text is ['\uFEFF', ..] ? text[1..] : text;
            FuzzAssert.Equal(Describe(ReferenceParser.Parse(referenceText, separator, quote, comment)), expected, "The records are not the records of the reference parser");
        }

        if (separator > 0x7F || quote > 0x7F)
            return;

        // UTF-8 cannot represent a lone surrogate: the UTF-8 readers read the text with replacement characters
        var bytes = Encoding.UTF8.GetBytes(text);
        var expectedUtf8 = ReadUtf16(CsvReader.CreateFromString(Encoding.UTF8.GetString(bytes), options));
        foreach (var vectorSize in VectorSizes)
        {
            FuzzAssert.Equal(expectedUtf8, ReadUtf8(Utf8CsvReader.Create(bytes, options with { VectorSize = vectorSize })), "The UTF-8 reader reads different records; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
        }

        FuzzAssert.Equal(expectedUtf8, ReadUtf8(Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), options)), "Reading the UTF-8 data in chunks gives different records");
        FuzzAssert.Equal(expectedUtf8, ReadUtf8(Utf8CsvReader.Create(bytes, options), async: true), "Reading the UTF-8 data asynchronously gives different records");
        FuzzAssert.Equal(expectedUtf8, ReadUtf8(Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), options), async: true), "Reading the UTF-8 data in chunks asynchronously gives different records");
        if (poolStrings)
        {
            FuzzAssert.Equal(ReadUtf8(Utf8CsvReader.Create(bytes, options with { PoolStrings = false })), expectedUtf8, "Pooling the strings of the UTF-8 reader gives different records");
        }

        FuzzAssert.Equal(expectedUtf8, ReadUtf16(CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), Encoding.UTF8, options)), "Reading the decoded stream gives different records");
        FuzzAssert.Equal(expectedUtf8, ReadUtf16(CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), Encoding.UTF8, options), async: true), "Reading the decoded stream asynchronously gives different records");
    }

    /// <summary>
    /// <c>options, text</c>: bits 0-5 of <c>options</c> are the number of elements that can be read and written after the text, and bits 6-7 pick the quote.
    /// The kernels that copy the values give the results of simple loops, in UTF-16 and in UTF-8: the text as the content of a quoted value, whatever the
    /// elements after it, is unescaped the same way with and without vectors; the text with its quotes doubled is unescaped to the text; a value is
    /// copied as is only when it has no special character.
    /// </summary>
    [FuzzTarget("csv-value-kernels", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetValueKernelsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ValueKernels(byte options, string text)
    {
        var margin = options & 0x3F;
        var quote = (options >> 6) switch { 0 => '"', 1 => '\'', 2 => '\0', _ => 'a' };
        CheckKernels(text.ToCharArray(), quote, ',', '\r', '\n', margin);
        CheckKernels(Encoding.UTF8.GetBytes(text), (byte)quote, (byte)',', (byte)'\r', (byte)'\n', margin);

        var ascii = new byte[text.Length];
        var isPlainAscii = !text.AsSpan().ContainsAnyExceptInRange('\0', '\x7F') && !text.AsSpan().ContainsAny([',', quote, '\r', '\n']);
        FuzzAssert.Equal(isPlainAscii, CsvSimd.TryCopyPlainAscii(text, ascii, (byte)',', (byte)quote), "The check of an ASCII value without special character is wrong");
        if (isPlainAscii)
        {
            FuzzAssert.True(ascii.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text)), "The converted value is different");
        }
    }

    private static void CheckKernels<T>(T[] value, T quote, T separator, T cr, T lf, int margin)
        where T : unmanaged, IBinaryInteger<T>
    {
        // The elements after the content are quotes, which are not in the value
        var source = new T[value.Length + margin];
        source.AsSpan().Fill(quote);
        value.CopyTo(source, 0);
        var expected = new List<T>();
        var position = 0;
        for (; position < value.Length; position++)
        {
            if (value[position] == quote && (++position == value.Length || value[position] != quote))
                break;

            expected.Add(value[position]);
        }

        expected.AddRange(value.AsSpan(position));
        foreach (var vectorized in (bool[])[false, true])
        {
            var unescaped = new T[value.Length + margin];
            var written = CsvSimd.Unescape(source, value.Length, unescaped, quote, vectorized);
            FuzzAssert.True(unescaped.AsSpan(0, written).SequenceEqual(expected.ToArray()), "The unescaped value is different; vectorized: " + vectorized);
        }

        var quoteCount = value.AsSpan().Count(quote);
        var doubled = new T[value.Length + quoteCount];
        FuzzAssert.Equal(doubled.Length, CsvSimd.DoubleQuotes(value, quoteCount, doubled, quote), "The length of the value with its quotes doubled is wrong");
        var expectedDoubled = new List<T>();
        foreach (var item in value)
        {
            expectedDoubled.Add(item);
            if (item == quote)
            {
                expectedDoubled.Add(item);
            }
        }

        FuzzAssert.True(doubled.AsSpan().SequenceEqual(expectedDoubled.ToArray()), "The quotes are not doubled");
        var roundTrip = new T[doubled.Length];
        var roundTripLength = CsvSimd.Unescape(doubled, doubled.Length, roundTrip, quote, vectorized: true);
        FuzzAssert.True(roundTrip.AsSpan(0, roundTripLength).SequenceEqual(value), "The value does not round-trip");

        var copy = new T[value.Length];
        var isPlain = !value.AsSpan().ContainsAny([separator, quote, cr, lf]);
        FuzzAssert.Equal(isPlain, CsvSimd.TryCopyPlain(value, copy, separator, quote), "The check of a value without special character is wrong");
        FuzzAssert.True(!isPlain || copy.AsSpan().SequenceEqual(value), "The copied value is different");
    }

    /// <summary>
    /// <c>dialect, chunks, text</c>, as <see cref="Reader"/>; bit 6 of <c>chunks</c> sets <see cref="CsvReaderOptions.ValidateColumnCount"/> and bit 7
    /// trims the spaces around the values. With a bad data handler that accepts every error, the readers return the records of non-strict mode; the errors
    /// are the same whatever the SIMD path, the chunks and whether the data is read asynchronously, they are in the order of the data and point into the
    /// records, and strict mode throws the first one, at the same position when reading asynchronously. With a handler that skips every record with an error,
    /// the readers return the other records. Reading again after each exception of strict mode returns the same records, and throws the same errors. There is
    /// no current record after an exception.
    /// </summary>
    [FuzzTarget("csv-reader-bad-data")]
    [FuzzSeedSource(nameof(GetReaderBadDataSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "ReadContinuing disposes the readers")]
    internal static void ReaderBadData(byte dialect, byte chunks, string text)
    {
        var separator = ReaderSeparators[dialect & 0x07];
        var quote = ReaderQuotes[(dialect >> 3) & 0x07];
        if (separator is '\r' or '\n' || quote is '\r' or '\n' || quote == separator)
            return;

        var validateColumnCount = (chunks & 0x40) != 0;
        var options = new CsvReaderOptions
        {
            Separator = separator,
            Quote = quote,
            HasHeaderRow = (dialect & 0x40) != 0,
            CommentCharacter = (dialect & 0x80) != 0 ? '#' : null,
            Trim = (chunks & 0x80) != 0 ? CsvTrimOptions.Outer : CsvTrimOptions.None,
            BufferSize = 1 + (chunks % 17),
        };

        // Without a handler, the column count is only checked in strict mode: a record with other columns throws
        var lenient = Describe([.. ReadWithErrors(options, o => CsvReader.CreateFromString(text, o), action: null, out _)]);
        options = options with { ValidateColumnCount = validateColumnCount };
        var acceptedRecords = ReadWithErrors(options, o => CsvReader.CreateFromString(text, o), CsvBadDataAction.Accept, out var errors);
        var accepted = Describe([.. acceptedRecords]);
        var acceptedErrors = DescribeErrors(errors);
        FuzzAssert.Equal(lenient, accepted, "Accepting every error does not read the records of non-strict mode");
        CheckErrors(text.Length, acceptedRecords, errors);

        foreach (var vectorSize in VectorSizes)
        {
            var records = ReadWithErrors(options with { VectorSize = vectorSize }, o => CsvReader.CreateFromString(text, o), CsvBadDataAction.Accept, out var otherErrors);
            FuzzAssert.Equal(accepted + "\n" + acceptedErrors, Describe([.. records]) + "\n" + DescribeErrors(otherErrors), "A SIMD path reports different errors; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
        }

        var chunkedRecords = ReadWithErrors(options, o => CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), o), CsvBadDataAction.Accept, out var chunkedErrors);
        FuzzAssert.Equal(accepted + "\n" + acceptedErrors, Describe([.. chunkedRecords]) + "\n" + DescribeErrors(chunkedErrors), "Reading the text in chunks reports different errors");
        var asyncRecords = ReadWithErrors(options, o => CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), o), CsvBadDataAction.Accept, out var asyncErrors, async: true);
        FuzzAssert.Equal(accepted + "\n" + acceptedErrors, Describe([.. asyncRecords]) + "\n" + DescribeErrors(asyncErrors), "Reading the text in chunks asynchronously reports different errors");

        // Strict mode throws the first error, at the same position when reading asynchronously
        var strict = ReadStrict(o => CsvReader.CreateFromString(text, o), async: false);
        FuzzAssert.Equal(errors.Count > 0 ? errors[0].Exception : null, strict?.Message, "Strict mode does not throw the first error: " + acceptedErrors);
        FuzzAssert.Equal(DescribeException(strict), DescribeException(ReadStrict(o => CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), o), async: true)), "Strict mode throws another exception when reading asynchronously");

        // Skipping every record with an error returns the other records. A skipped header row makes the next row the header row, and the expected
        // number of columns comes from the first record that is not skipped: the records are compared when neither applies.
        var skippedRecords = ReadWithErrors(options, o => CsvReader.CreateFromString(text, o), CsvBadDataAction.Skip, out var skipErrors);
        if (!validateColumnCount && errors.TrueForAll(e => e.RowIndex is not null))
        {
            var skippedRows = errors.Select(e => e.RowIndex!.Value).ToHashSet();
            FuzzAssert.Equal(Describe([.. acceptedRecords.Where((_, index) => !skippedRows.Contains(index))]), Describe([.. skippedRecords]), "Skipping the records with an error does not return the other records");
            FuzzAssert.Equal(DescribeErrors([.. errors.DistinctBy(e => e.RowIndex)]), DescribeErrors(skipErrors), "Skipping the records reports other errors than the first error of each record");
        }

        // Reading again after each exception continues as when the handler skips the record
        var strictOptions = options with { Strict = true };
        var expectedContinuing = Describe([.. skippedRecords]) + "\n" + string.Join("\n", skipErrors.Select(e => e.Exception));
        foreach (var vectorSize in VectorSizes)
        {
            FuzzAssert.Equal(expectedContinuing, ReadContinuing(CsvReader.CreateFromString(text, strictOptions with { VectorSize = vectorSize }), async: false), "Reading again after an exception does not continue with the next record; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
        }

        FuzzAssert.Equal(expectedContinuing, ReadContinuing(CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), strictOptions), async: false), "Reading the text in chunks again after an exception does not continue with the next record");
        FuzzAssert.Equal(expectedContinuing, ReadContinuing(CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), strictOptions), async: true), "Reading the text in chunks asynchronously again after an exception does not continue with the next record");
        FuzzAssert.Equal(expectedContinuing, ReadContinuing(CsvReader.CreateFromString(text, strictOptions), async: true), "Reading the text asynchronously again after an exception does not continue with the next record");

        if (separator > 0x7F || quote > 0x7F)
            return;

        // UTF-8 cannot represent a lone surrogate: the UTF-8 readers read the text with replacement characters. The positions are in bytes.
        var bytes = Encoding.UTF8.GetBytes(text);
        var expectedUtf8 = Describe([.. ReadWithErrors(options, o => CsvReader.CreateFromString(Encoding.UTF8.GetString(bytes), o), CsvBadDataAction.Accept, out var expectedUtf8Errors)]) + "\n" + DescribeWithoutPositions(expectedUtf8Errors);
        foreach (var vectorSize in VectorSizes)
        {
            var records = ReadWithErrors(options with { VectorSize = vectorSize }, o => Utf8CsvReader.Create(bytes, o), CsvBadDataAction.Accept, out var utf8Errors);
            CheckErrors(bytes.Length, records, utf8Errors);
            FuzzAssert.Equal(expectedUtf8, Describe([.. records]) + "\n" + DescribeWithoutPositions(utf8Errors), "The UTF-8 reader reports different errors; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
        }

        var chunkedUtf8 = ReadWithErrors(options, o => Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), o), CsvBadDataAction.Accept, out var chunkedUtf8Errors);
        FuzzAssert.Equal(expectedUtf8, Describe([.. chunkedUtf8]) + "\n" + DescribeWithoutPositions(chunkedUtf8Errors), "Reading the UTF-8 data in chunks reports different errors");

        // Reading asynchronously reports the errors at the same positions, in bytes
        var memoryUtf8 = ReadWithErrors(options, o => Utf8CsvReader.Create(bytes, o), CsvBadDataAction.Accept, out var memoryUtf8Errors);
        var asyncUtf8 = ReadWithErrors(options, o => Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), o), CsvBadDataAction.Accept, out var asyncUtf8Errors, async: true);
        FuzzAssert.Equal(Describe([.. memoryUtf8]) + "\n" + DescribeErrors(memoryUtf8Errors), Describe([.. asyncUtf8]) + "\n" + DescribeErrors(asyncUtf8Errors), "Reading the UTF-8 data in chunks asynchronously reports different errors");
        FuzzAssert.Equal(DescribeException(ReadStrictUtf8(o => Utf8CsvReader.Create(bytes, o), async: false)), DescribeException(ReadStrictUtf8(o => Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), o), async: true)), "Strict mode throws another exception when reading UTF-8 data asynchronously");

        // The records before and after each exception are the same when reading asynchronously
        var continuingUtf8 = ReadContinuingUtf8(Utf8CsvReader.Create(bytes, strictOptions), async: false);
        FuzzAssert.Equal(continuingUtf8, ReadContinuingUtf8(Utf8CsvReader.Create(bytes, strictOptions), async: true), "Reading the UTF-8 data asynchronously again after an exception does not continue with the next record");
        FuzzAssert.Equal(continuingUtf8, ReadContinuingUtf8(Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), strictOptions), async: true), "Reading the UTF-8 data in chunks asynchronously again after an exception does not continue with the next record");

        // Reads until the end of the data, whatever the exceptions
        static string ReadContinuing(CsvReader reader, bool async)
        {
            using (reader)
            {
                var records = new List<string[]>();
                var exceptions = new List<string>();
                while (true)
                {
                    FuzzAssert.True(records.Count + exceptions.Count <= 1_000_000, "The reader does not reach the end of the data");
                    try
                    {
                        if (!(async ? reader.ReadAsync().AsTask().GetAwaiter().GetResult() : reader.Read()))
                            return Describe([.. records]) + "\n" + string.Join("\n", exceptions);

                        records.Add(reader.Current.ToStringArray());
                    }
                    catch (CsvException ex)
                    {
                        exceptions.Add(ex.Message);
                        FuzzAssert.False(HasCurrent(reader), "There is a current record after an exception");
                    }
                }
            }
        }

        static string ReadContinuingUtf8(Utf8CsvReader reader, bool async)
        {
            using (reader)
            {
                var records = new List<string[]>();
                var exceptions = new List<string>();
                while (true)
                {
                    FuzzAssert.True(records.Count + exceptions.Count <= 1_000_000, "The reader does not reach the end of the data");
                    try
                    {
                        if (!(async ? reader.ReadAsync().AsTask().GetAwaiter().GetResult() : reader.Read()))
                            return Describe([.. records]) + "\n" + string.Join("\n", exceptions);

                        records.Add(reader.Current.ToStringArray());
                    }
                    catch (CsvException ex)
                    {
                        exceptions.Add(ex.Message);
                        FuzzAssert.False(HasCurrentUtf8(reader), "There is a current record after an exception");
                    }
                }
            }
        }

        static bool HasCurrent(CsvReader reader)
        {
            try
            {
                _ = reader.Current;
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        static bool HasCurrentUtf8(Utf8CsvReader reader)
        {
            try
            {
                _ = reader.Current;
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        CsvException? ReadStrict(Func<CsvReaderOptions, CsvReader> create, bool async)
        {
            try
            {
                ReadWithErrors(options with { Strict = true }, create, action: null, out _, async);
                return null;
            }
            catch (CsvException ex)
            {
                return ex;
            }
        }

        CsvException? ReadStrictUtf8(Func<CsvReaderOptions, Utf8CsvReader> create, bool async)
        {
            try
            {
                ReadWithErrors(options with { Strict = true }, create, action: null, out _, async);
                return null;
            }
            catch (CsvException ex)
            {
                return ex;
            }
        }

        static string DescribeErrors(List<BadData> errors) => string.Join("\n", errors);

        static string DescribeWithoutPositions(List<BadData> errors) => string.Join("\n", errors.Select(e => e with { Position = 0, Exception = "" }));
    }

    /// <summary>
    /// <c>dialect, chunks, text</c>: <c>dialect</c> picks the quote (bits 0-1), and whether <c>#</c> starts comment lines (bit 2), the empty lines are skipped
    /// (bit 3) and the spaces around the values are trimmed (bit 4). Bits 5-6 make <c>,</c>, <c>;</c> or <c>|</c> start the comment lines instead of <c>#</c>.
    /// The readers detect the separator that a reference detector finds in the first record, which is neither the quote nor the comment character, whatever the
    /// encoding and the chunks, and read the records that an explicit separator gives.
    /// </summary>
    [FuzzTarget("csv-detect-separator")]
    [FuzzSeedSource(nameof(GetDetectSeparatorSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(DetectSeparatorTokens))]
    internal static void DetectSeparator(byte dialect, byte chunks, string text)
    {
        char? quote = (dialect & 0x03) switch { 0 => '"', 1 => ',', 2 => ';', _ => null };
        var options = new CsvReaderOptions
        {
            Separator = null,
            Quote = quote,
            HasHeaderRow = false,
            CommentCharacter = (dialect & 0x04) != 0 ? "#,;|"[(dialect >> 5) & 0x03] : null,
            SkipEmptyLines = (dialect & 0x08) != 0,
            Trim = (dialect & 0x10) != 0 ? CsvTrimOptions.Outer : CsvTrimOptions.None,
            BufferSize = 1 + (chunks % 17),
        };

        // The limit of the detection is in elements of the encoding
        if (text.Length > 16 * 1024)
            return;

        if (options.CommentCharacter is { } comment && (comment == quote || (dialect & 0x80) != 0))
        {
            try
            {
                using var reader = CsvReader.CreateFromString(text, options with { Separator = comment == quote ? null : comment });
                FuzzAssert.Fail("The reader accepts a comment character that is the separator or the quote character");
            }
            catch (ArgumentException)
            {
            }

            if (comment == quote)
                return;
        }

        var separator = DetectSeparator(text is ['\uFEFF', ..] ? text[1..] : text, options);
        FuzzAssert.True(separator != quote && separator != options.CommentCharacter, "The separator is the quote or the comment character");
        var expected = ReadUtf16(CsvReader.CreateFromString(text, options with { Separator = separator }));
        Check(CsvReader.CreateFromString(text, options), expected);
        Check(CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), options), expected);

        var bytes = Encoding.UTF8.GetBytes(text);
        var expectedUtf8 = ReadUtf8(Utf8CsvReader.Create(bytes, options with { Separator = separator }));
        CheckUtf8(Utf8CsvReader.Create(bytes, options), expectedUtf8);
        CheckUtf8(Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), options), expectedUtf8);

        void Check(CsvReader reader, string expected)
        {
            FuzzAssert.Equal(expected, ReadUtf16(reader), "The records are not the ones of the detected separator");
            FuzzAssert.Equal(separator, reader.Separator, "The separator is not the one of the first record");
        }

        void CheckUtf8(Utf8CsvReader reader, string expected)
        {
            FuzzAssert.Equal(expected, ReadUtf8(reader), "The UTF-8 records are not the ones of the detected separator");
            FuzzAssert.Equal(separator, reader.Separator, "The UTF-8 separator is not the one of the first record");
        }
    }

    // Finds the first record, then counts the candidates outside its quoted values
    private static char DetectSeparator(string text, CsvReaderOptions options)
    {
        const string Candidates = ",;\t|";
        var start = 0;
        while (start < text.Length)
        {
            var isComment = text[start] == options.CommentCharacter;
            if (!isComment && !(options.SkipEmptyLines && text[start] is '\r' or '\n'))
                break;

            var lineEnd = text.IndexOfAny(['\r', '\n'], start);
            if (lineEnd < 0)
            {
                start = text.Length;
                break;
            }

            start = lineEnd + (text.AsSpan(lineEnd).StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1);
        }

        var unquoted = new StringBuilder();
        var value = "";
        for (var i = start; i < text.Length && text[i] is not ('\r' or '\n'); i++)
        {
            var c = text[i];
            if (c == options.Quote && (value.Length == 0 || (options.Trim is CsvTrimOptions.Outer && value.Trim(' ').Length == 0)))
            {
                var end = i + 1;
                while (end < text.Length)
                {
                    if (text[end] != c)
                    {
                        end++;
                    }
                    else if (end + 1 < text.Length && text[end + 1] == c)
                    {
                        end += 2;
                    }
                    else
                    {
                        break;
                    }
                }

                i = end;
                value = "quoted";
            }
            else if (c != options.Quote && c != options.CommentCharacter && Candidates.Contains(c, StringComparison.Ordinal))
            {
                unquoted.Append(c);
                value = "";
            }
            else
            {
                value += c;
            }
        }

        var found = unquoted.ToString();
        var best = Candidates.OrderByDescending(candidate => found.Count(c => c == candidate)).First();
        return found.Length > 0 ? best : Candidates.First(candidate => candidate != options.Quote && candidate != options.CommentCharacter);
    }

    /// <summary>
    /// <c>limit, chunks, text</c>: reading the text in chunks with a maximum row length returns the records up to the first one that is longer than the
    /// limit, whose length does not count its line terminator, then throws. It does not throw when there is no such record. When bit 7 of <c>chunks</c> is
    /// set, <c>#</c> starts comment lines, whose length is not limited. When bit 6 is set, a record with more than 1 to 8 columns, given by <c>limit</c>, throws
    /// too, also when the text is in memory. Reading again throws the same exception.
    /// </summary>
    [FuzzTarget("csv-max-row-length")]
    [FuzzSeedSource(nameof(GetMaxRowLengthSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The target disposes the readers")]
    internal static void MaxRowLength(byte limitByte, byte chunks, string text)
    {
        var limit = 1 + limitByte;
        var maxColumnCount = (chunks & 0x40) != 0 ? 1 + (limitByte & 0x07) : int.MaxValue;
        var options = new CsvReaderOptions { HasHeaderRow = false, BufferSize = 1 + (chunks % 17), CommentCharacter = (chunks & 0x80) != 0 ? '#' : null };
        var columnLimited = maxColumnCount is int.MaxValue ? options : options with { MaxColumnCount = maxColumnCount };
        var limited = columnLimited with { MaxRowLength = limit };

        var bytes = Encoding.UTF8.GetBytes(text);
        var rows = new List<(int Length, int ColumnCount)>();
        var utf8Rows = new List<(int Length, int ColumnCount)>();
        using (var parser = new CsvParser<char>(options, source: null, text.AsMemory()))
        {
            while (parser.Read())
            {
                rows.Add((parser.RowSpan.Length, parser.ColumnCount));
            }
        }

        using (var parser = new CsvParser<byte>(options, source: null, bytes))
        {
            while (parser.Read())
            {
                utf8Rows.Add((parser.RowSpan.Length, parser.ColumnCount));
            }
        }

        using (var reader = CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer(chunks)), limited))
        {
            FuzzAssert.Equal(Expect(rows, limit, maxColumnCount), Read(reader.Read, () => reader.Current.ColumnCount), "The UTF-16 reader does not apply the limits");
        }

        using (var reader = Utf8CsvReader.Create(new ChunkedStream(bytes, new ChunkSizer(chunks)), limited))
        {
            FuzzAssert.Equal(Expect(utf8Rows, limit, maxColumnCount), Read(reader.Read, () => reader.Current.ColumnCount), "The UTF-8 reader does not apply the limits");
        }

        if (maxColumnCount is int.MaxValue)
            return;

        foreach (var vectorSize in VectorSizes)
        {
            using var reader = CsvReader.CreateFromString(text, columnLimited with { VectorSize = vectorSize });
            FuzzAssert.Equal(Expect(rows, int.MaxValue, maxColumnCount), Read(reader.Read, () => reader.Current.ColumnCount), "The UTF-16 reader does not apply the maximum column count; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
            using var utf8Reader = Utf8CsvReader.Create(bytes, columnLimited with { VectorSize = vectorSize });
            FuzzAssert.Equal(Expect(utf8Rows, int.MaxValue, maxColumnCount), Read(utf8Reader.Read, () => utf8Reader.Current.ColumnCount), "The UTF-8 reader does not apply the maximum column count; vector size: " + vectorSize.ToString(CultureInfo.InvariantCulture));
        }

        // The number of columns of the records before the error, and whether there is an error
        static string Expect(List<(int Length, int ColumnCount)> rows, int maxLength, int maxColumnCount)
        {
            var valid = rows.TakeWhile(row => row.Length <= maxLength && row.ColumnCount <= maxColumnCount).Select(row => row.ColumnCount.ToString(CultureInfo.InvariantCulture)).ToList();
            return string.Join(' ', valid) + (valid.Count < rows.Count ? " error" : "");
        }

        static string Read(Func<bool> read, Func<int> getColumnCount)
        {
            var columnCounts = new List<string>();
            try
            {
                while (read())
                {
                    columnCounts.Add(getColumnCount().ToString(CultureInfo.InvariantCulture));
                }
            }
            catch (CsvException ex)
            {
                try
                {
                    read();
                    FuzzAssert.Fail("Reading again after a limit is reached does not throw");
                }
                catch (CsvException other)
                {
                    FuzzAssert.Equal(DescribeException(ex), DescribeException(other), "Reading again after a limit is reached throws another exception");
                }

                return string.Join(' ', columnCounts) + " error";
            }

            return string.Join(' ', columnCounts);
        }
    }

    /// <summary>
    /// <c>options, values</c>: the records of a struct whose members have names that collide, with callbacks that change them, are read back as they were
    /// written, with the generated metadata and with reflection, as UTF-16 and as UTF-8. <c>options</c> picks the naming policy (bit 0), whether the case is
    /// ignored (bit 1), the fields are included (bit 2) and the records are converted in parallel (bit 3).
    /// </summary>
    [FuzzTarget("csv-duplicate-names")]
    [FuzzSeedSource(nameof(GetDuplicateNamesSeeds))]
    internal static void DuplicateNames(byte flags, ReadOnlySpan<byte> data)
    {
        var includeFields = (flags & 0x04) != 0;
        var options = new CsvSerializerOptions
        {
            PropertyNamingPolicy = (flags & 0x01) != 0 ? CsvNamingPolicy.CamelCase : null,
            PropertyNameCaseInsensitive = (flags & 0x02) != 0,
            IncludeFields = includeFields,
            MaxDegreeOfParallelism = (flags & 0x08) != 0 ? 2 : 1,
        };

        var records = new List<FuzzDuplicateNames>();
        while (data.Length >= 5)
        {
            records.Add(new FuzzDuplicateNames { Value = data[0], value = data[1], First = data[2], Second = data[3], Field = data[4] });
            data = data[5..];
        }

        var expected = string.Join("\n", records.Select(record => Describe(record with { Field = includeFields ? record.Field : 0 })));
        var generated = new FuzzCsvContext(options).FuzzDuplicateNames;
        var reflection = options.GetTypeInfo<FuzzDuplicateNames>();
        var text = CsvSerializer.Serialize(records, generated);
        FuzzAssert.Equal(text, CsvSerializer.Serialize(records, reflection), "The generated metadata and the reflection write different text");
        foreach (var typeInfo in new[] { generated, reflection })
        {
            FuzzAssert.Equal(expected, string.Join("\n", CsvSerializer.Deserialize(text, typeInfo).Select(Describe)), "The records read back are not the records written; text: " + FuzzAssert.Format(text));
            FuzzAssert.Equal(expected, string.Join("\n", CsvSerializer.Deserialize(CsvSerializer.SerializeToUtf8Bytes(records, typeInfo), typeInfo).Select(Describe)), "The UTF-8 records read back are not the records written");
        }

        static string Describe(FuzzDuplicateNames record) => string.Create(CultureInfo.InvariantCulture, $"{record.Value} {record.value} {record.First} {record.Second} {record.Field}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDetectSeparatorSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            yield return FuzzSeed.FromText("detect-" + name, [(byte)(index % 32), (byte)(index % 3 is 0 ? 0 : 0x13)], text);
            index++;
        }

        string[] texts = [",hello,\n", "# metadata\nName;Age\nAlice;30", "\n\n# x,y,z\r\n\r\na;b", "\"a,\n,,\n\";b\nc,d,e,f", "a\",b;c;d", "a; \",,,,\"", "# only,a,comment\r", "a;\"b"];
        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText("detect-line-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i is 0 ? 1 : 0x1C), 1], texts[i]);
        }

        // Each comment character with each quote
        for (var dialect = 0; dialect < 16; dialect++)
        {
            yield return FuzzSeed.FromText("detect-comment-" + dialect.ToString(CultureInfo.InvariantCulture), [(byte)(0x84 | (dialect & 0x03) | ((dialect & 0x0C) << 3)), 1], ",;|c\n;,c\n|c\na,,b;;c|d\n1,2");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMaxRowLengthSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            yield return FuzzSeed.FromText("max-row-" + name, [(byte)(index % 40), (byte)(index % 3 is 0 ? 0 : 0x13)], text);
            index++;
        }

        string[] texts = ["0123456789", "0123456789\n", "0123456789\r\nb", "\uFEFF0123456789\r", "01234567890\r\n", "\"01234567\r\n\"", "\"01234567\""];
        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText("max-row-boundary-" + i.ToString(CultureInfo.InvariantCulture), [9, 0x10], texts[i]);
        }

        // Comments longer than the limit, and records around the maximum number of columns
        string[] limitTexts = ["# a comment longer than the limit\r\na,b\n#\n# another long comment\rc", "a,b,c\nd,e,f,g\nh", "a,b,c\r\nd,\"e\",f\r\n", "#,,,,,,,,\na,b,c,d", ",,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,,"];
        for (var i = 0; i < limitTexts.Length; i++)
        {
            yield return FuzzSeed.FromText("max-row-limits-" + i.ToString(CultureInfo.InvariantCulture), [10, 0x80], limitTexts[i]);
            yield return FuzzSeed.FromText("max-row-columns-" + i.ToString(CultureInfo.InvariantCulture), [0xFA, 0xC3], limitTexts[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDuplicateNamesSeeds()
    {
        for (var flags = 0; flags < 16; flags++)
        {
            yield return ("duplicate-names-" + flags.ToString(CultureInfo.InvariantCulture), [(byte)flags, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        }
    }

    private static void CheckErrors(int length, List<string[]> records, List<BadData> errors)
    {
        BadData? previous = null;
        foreach (var error in errors)
        {
            FuzzAssert.True(error.Position >= 0 && error.Position <= length, "The position of an error is out of the data: " + error);
            FuzzAssert.True(error.LineNumber >= 1, "The line number of an error is not positive: " + error);
            if (previous is not null)
            {
                FuzzAssert.True(error.Position >= previous.Position && error.LineNumber >= previous.LineNumber, "The errors are not in the order of the data: " + error);
            }

            if (error.RowIndex is { } rowIndex)
            {
                FuzzAssert.True(previous?.RowIndex is null || rowIndex >= previous.RowIndex, "The row indexes of the errors decrease: " + error);
                FuzzAssert.True(rowIndex < records.Count, "The row index of an error is not the index of a record: " + error);
                if (error.ColumnIndex is { } columnIndex)
                {
                    FuzzAssert.True(columnIndex >= 0 && columnIndex < records[(int)rowIndex].Length, "The column of an error is not a column of the record: " + error);
                }
            }
            else
            {
                FuzzAssert.True(previous is null || previous.RowIndex is null, "An error of the header row follows an error of a record: " + error);
            }

            FuzzAssert.Equal(error.Kind is CsvBadDataKind.ColumnCountMismatch, error.ColumnIndex is null, "Only a column count error is about the whole record: " + error);
            previous = error;
        }
    }

    private static List<string[]> ReadWithErrors(CsvReaderOptions options, Func<CsvReaderOptions, CsvReader> create, CsvBadDataAction? action, out List<BadData> errors, bool async = false)
    {
        var list = new List<BadData>();
        errors = list;
        if (action is { } value)
        {
            options = options with { BadDataHandler = context => { list.Add(BadData.Create(context)); return value; } };
        }

        using var reader = create(options);
        var records = new List<string[]>();
        while (async ? reader.ReadAsync().AsTask().GetAwaiter().GetResult() : reader.Read())
        {
            FuzzAssert.True(records.Count <= 1_000_000, "The reader returns too many records");
            records.Add(reader.Current.ToStringArray());
        }

        return records;
    }

    private static List<string[]> ReadWithErrors(CsvReaderOptions options, Func<CsvReaderOptions, Utf8CsvReader> create, CsvBadDataAction? action, out List<BadData> errors, bool async = false)
    {
        var list = new List<BadData>();
        errors = list;
        if (action is { } value)
        {
            options = options with { BadDataHandler = context => { list.Add(BadData.Create(context)); return value; } };
        }

        using var reader = create(options);
        var records = new List<string[]>();
        while (async ? reader.ReadAsync().AsTask().GetAwaiter().GetResult() : reader.Read())
        {
            FuzzAssert.True(records.Count <= 1_000_000, "The reader returns too many records");
            records.Add(reader.Current.ToStringArray());
        }

        return records;
    }

    /// <summary>
    /// <c>text</c>, as <see cref="Deserialize"/>, with a deserialization error handler. Ignoring every error never throws, and reads the records that the
    /// serializer reads without a handler when it reports no error. Skipping the records with an error reads the other records. The generated metadata,
    /// the reflection-based metadata and the UTF-8 path report the same errors.
    /// </summary>
    [FuzzTarget("csv-deserialize-errors")]
    [FuzzSeedSource(nameof(GetDeserializeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DeserializeErrors(string text)
    {
        var ignored = DeserializeWithErrors(text, utf8: false, generated: true, CsvDeserializationErrorAction.Ignore, out var errors);
        var reflection = DeserializeWithErrors(text, utf8: false, generated: false, CsvDeserializationErrorAction.Ignore, out var reflectionErrors);
        FuzzAssert.Equal(DescribeResult(ignored, errors), DescribeResult(reflection, reflectionErrors), "The generated metadata and the reflection report different errors");

        var withoutHandler = TryDeserialize(() => CsvSerializer.Deserialize(text, FuzzCsvContext.Default.FuzzRecord));
        FuzzAssert.Equal(errors.Count is 0 ? string.Join("\n", ignored) : "CsvException", withoutHandler, "The errors reported are not the errors that throw without a handler: " + string.Join("\n", errors));

        var skipped = DeserializeWithErrors(text, utf8: false, generated: true, CsvDeserializationErrorAction.SkipRecord, out var skipErrors);
        var skippedRows = errors.Select(e => e.RowIndex).ToHashSet();
        FuzzAssert.Equal(DescribeResult([.. ignored.Where((_, index) => !skippedRows.Contains(index))], [.. errors.DistinctBy(e => e.RowIndex)]), DescribeResult(skipped, skipErrors), "Skipping the records with an error does not return the other records, or reports other errors than the first error of each record");

        // UTF-8 cannot represent a lone surrogate: the UTF-8 path reads the text with replacement characters
        var utf8Text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        var expectedUtf8 = DeserializeWithErrors(utf8Text, utf8: false, generated: true, CsvDeserializationErrorAction.Ignore, out var expectedUtf8Errors);
        var actualUtf8 = DeserializeWithErrors(utf8Text, utf8: true, generated: true, CsvDeserializationErrorAction.Ignore, out var utf8Errors);
        FuzzAssert.Equal(DescribeResult(expectedUtf8, expectedUtf8Errors), DescribeResult(actualUtf8, utf8Errors), "Reading UTF-8 data reports different errors");

        static string DescribeResult(List<string> records, List<DeserializeError> errors) => string.Join("\n", records) + "\n" + string.Join("\n", errors);

        static List<string> DeserializeWithErrors(string text, bool utf8, bool generated, CsvDeserializationErrorAction action, out List<DeserializeError> errors)
        {
            var state = new DeserializeErrorState(action);
            s_deserializeErrorState = state;
            try
            {
                List<FuzzRecord> records;
                if (generated)
                {
                    var typeInfo = ErrorHandlerCsvContext.FuzzRecord;
                    records = utf8 ? CsvSerializer.Deserialize(new MemoryStream(Encoding.UTF8.GetBytes(text)), typeInfo) : CsvSerializer.Deserialize(text, typeInfo);
                }
                else
                {
                    records = CsvSerializer.Deserialize<FuzzRecord>(text, ErrorHandlerSerializerOptions);
                }

                errors = state.Errors;
                return [.. records.Select(Describe)];
            }
            finally
            {
                s_deserializeErrorState = null;
            }
        }
    }

    /// <summary>
    /// <c>mode, text</c>: converting the records on the thread pool, in batches of 1 to 8 records (bits 0-2 of <c>mode</c>) with 1 to 4 pending batches
    /// (bits 3-4), from UTF-16 or UTF-8 (bit 5), returns the records that converting them one by one returns, in the same order, then throws the same
    /// exception. With a deserialization error handler that ignores the errors or skips the records (bits 6-7), it reports the same errors, in any order.
    /// Reading the data from a stream in chunks, into a small buffer that the batches borrow, gives the same result. The public overloads give the same
    /// result, pooling the strings when bit 0 is set.
    /// </summary>
    [FuzzTarget("csv-deserialize-parallel")]
    [FuzzSeedSource(nameof(GetDeserializeParallelSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DeserializeParallel(byte mode, string text)
    {
        var maxBatchRows = 1 + (mode & 7);
        var maxPendingBatches = 1 + ((mode >> 3) & 3);
        var utf8 = (mode & 0x20) != 0;
        CsvDeserializationErrorAction? action = (mode >> 6) switch
        {
            1 => CsvDeserializationErrorAction.Ignore,
            2 => CsvDeserializationErrorAction.SkipRecord,
            _ => null,
        };

        var bytes = Encoding.UTF8.GetBytes(text);
        var expected = Read(parallel: false);
        FuzzAssert.Equal(expected, Read(parallel: true), "Converting the records in parallel gives other records, errors or exceptions");
        FuzzAssert.Equal(expected, Read(parallel: true, chunked: true), "Converting the records of a stream in parallel gives other records, errors or exceptions");

        // The public overloads, with the default size of the batches, pooling the strings when bit 0 is set: the batches share the pool
        var options = new CsvSerializerOptions { MaxDegreeOfParallelism = maxPendingBatches + 1, PoolStrings = (mode & 1) != 0 };
        var expectedRecords = TryDeserialize(() => utf8 ? CsvSerializer.Deserialize(new MemoryStream(bytes), FuzzCsvContext.Default.FuzzRecord) : CsvSerializer.Deserialize(text, FuzzCsvContext.Default.FuzzRecord));
        var actualRecords = TryDeserialize(() => utf8 ? CsvSerializer.Deserialize(new MemoryStream(bytes), new FuzzCsvContext(options).FuzzRecord) : CsvSerializer.Deserialize(text, new FuzzCsvContext(options).FuzzRecord));
        FuzzAssert.Equal(expectedRecords, actualRecords, "Deserialize with MaxDegreeOfParallelism gives other records");

        string Read(bool parallel, bool chunked = false)
        {
            var errors = new List<string>();
            var serializerOptions = new CsvSerializerOptions
            {
                DeserializationErrorHandler = action is { } value
                    ? context =>
                    {
                        // Called from the tasks that convert the records
                        lock (errors)
                        {
                            errors.Add(string.Create(CultureInfo.InvariantCulture, $"{context.Kind} {context.RowIndex} {context.LineNumber} {context.Position} {context.ColumnIndex} {context.MemberName} {context.RawValue}"));
                        }

                        return value;
                    }
                    : null,
            };

            var typeInfo = new FuzzCsvContext(serializerOptions).FuzzRecord;
            var records = new List<string>();
            var exception = "";

            // A buffer of a few records: the parser reads the next records into a new buffer while the batches read the previous ones
            var readerOptions = chunked ? serializerOptions.ReaderOptions with { BufferSize = 1 + (maxBatchRows * 3) } : serializerOptions.ReaderOptions;
#pragma warning disable CA2000 // The parser disposes its source
            try
            {
                if (utf8)
                {
                    using var parser = chunked
                        ? new CsvParser<byte>(readerOptions, new StreamCsvSource(new ChunkedStream(bytes, new ChunkSizer(mode)), leaveOpen: false), default)
                        : new CsvParser<byte>(readerOptions, source: null, bytes);
                    ReadRecords(parser, typeInfo, parallel, maxPendingBatches, maxBatchRows, records);
                }
                else
                {
                    using var parser = chunked
                        ? new CsvParser<char>(readerOptions, new TextReaderCsvSource(new ChunkedTextReader(text, new ChunkSizer(mode)), leaveOpen: false), default)
                        : new CsvParser<char>(readerOptions, source: null, text.AsMemory());
                    ReadRecords(parser, typeInfo, parallel, maxPendingBatches, maxBatchRows, records);
                }
            }
            catch (CsvException ex)
            {
                exception = string.Create(CultureInfo.InvariantCulture, $"{ex.Message} {ex.RowIndex} {ex.LineNumber} {ex.Position} {ex.ColumnIndex}");
            }
#pragma warning restore CA2000

            errors.Sort(StringComparer.Ordinal);
            return string.Join("\n", records) + "\n" + exception + "\n" + string.Join("\n", errors);
        }

        static void ReadRecords<TChar>(CsvParser<TChar> parser, CsvTypeInfo<FuzzRecord> typeInfo, bool parallel, int maxPendingBatches, int maxBatchRows, List<string> records)
            where TChar : unmanaged, IBinaryInteger<TChar>
        {
            if (parallel)
            {
                using var deserializer = new CsvParallelDeserializer<FuzzRecord, TChar>(typeInfo, maxPendingBatches, maxBatchRows);
                while (deserializer.MoveNext(parser))
                {
                    foreach (var record in deserializer.Current)
                    {
                        records.Add(Describe(record));
                    }
                }

                return;
            }

            CsvRecordBinder<FuzzRecord>? binder = null;
            while (parser.Read())
            {
                binder ??= CsvRecordBinder<FuzzRecord>.Create(typeInfo, parser);
                if (binder.TryRead(parser, out var record))
                {
                    records.Add(Describe(record));
                }
            }

            if (binder is null)
            {
                CsvRecordBinder<FuzzRecord>.ValidateHeader(typeInfo, parser);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDeserializeParallelSeeds()
    {
        // Batches of 1 to 8 records, UTF-16 and UTF-8, without a handler, ignoring and skipping the errors
        byte[] modes = [0x00, 0x09, 0x23, 0x5A, 0x9F, 0x41, 0xB2, 0x07];
        var index = 0;
        foreach (var seed in GetDeserializeSeeds())
        {
            yield return ("parallel-" + seed.Name, [modes[index++ % modes.Length], .. seed.Data]);
        }
    }

    private static CsvDeserializationErrorAction OnDeserializationError(CsvDeserializationErrorContext context)
    {
        var state = s_deserializeErrorState ?? throw new InvalidOperationException("No deserialization is in progress");
        FuzzAssert.True(context.Type == typeof(FuzzRecord), "The error is not about the type read");
        FuzzAssert.Equal(context.Kind is CsvDeserializationErrorKind.ConversionFailed, context.RawValue is not null, "Only a conversion error has a value");
        FuzzAssert.Equal(context.Kind is CsvDeserializationErrorKind.ConversionFailed, context.Exception.InnerException is not null, "Only a conversion error has an inner exception");
        state.Errors.Add(new DeserializeError(context.Kind, context.RowIndex, context.LineNumber, context.ColumnIndex, context.MemberName, context.RawValue is null ? null : FuzzText.Escape(context.RawValue)));
        return state.Action;
    }

    /// <summary>
    /// <c>dialect, options, rows</c>: <c>dialect</c> picks the separator (bits 0-2), the quote (bits 3-4), the end of line (bits 5-6), and whether
    /// the UTF-8 writer writes the rows (bit 7); <c>options</c> says whether the first row is a header (bit 0), whether formulas are escaped (bit 6),
    /// whether every value is quoted (bit 7), and gives the number of characters each read returns (bits 1-5). An escaped formula reads back with its
    /// apostrophe prefix. The rows are separated by <c>FF</c> and their values by <c>FE</c>;
    /// <c>FD</c> alone is <see langword="null"/>. Without a quote, the values lose the separator and the line terminators, which cannot be written, and the
    /// formulas are not escaped. With a quote, bit 5 of <c>options</c> also quotes the values with outer spaces, for a reader that trims the values.
    /// </summary>
    [FuzzTarget("csv-roundtrip")]
    [FuzzSeedSource(nameof(GetRoundTripSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(RoundTripTokens))]
    internal static void RoundTrip(byte dialect, byte options, ReadOnlySpan<byte> data)
    {
        var separator = WriterSeparators[dialect & 0x07];
        var quote = WriterQuotes[(dialect >> 3) & 0x03];
        var newLine = EndOfLines[(dialect >> 5) & 0x03];
        var utf8 = (dialect & 0x80) != 0 && separator <= 0x7F && quote is null or <= (char)0x7F;
        var hasHeaderRow = (options & 1) != 0;
        var escapeFormulas = (options & 0x40) != 0 && quote is not null;
        var quoteMode = (options & 0x80) != 0 ? CsvQuoteMode.Always : CsvQuoteMode.AsNeeded;
        var trim = (options & 0x20) != 0 && quote is not null && separator is not ' ';

        var rows = new List<string?[]>();
        while (!data.IsEmpty)
        {
            var rowData = FuzzReader.ReadUntil(ref data, 0xFF);
            var values = new List<string?>();
            while (!rowData.IsEmpty)
            {
                var value = FuzzReader.ReadUntil(ref rowData, 0xFE);
                values.Add(value is [0xFD] ? null : RemoveUnquotable(FuzzText.Decode(value), separator, quote));
            }

            rows.Add([.. values]);
        }

        // A value that starts the data with a byte order mark is quoted
        if (quote is null && rows is [[{ } first, ..] firstRow, ..] && first is ['\uFEFF', ..])
        {
            firstRow[0] = first.TrimStart('\uFEFF');
        }

        var writerOptions = new CsvWriterOptions { Separator = separator, Quote = quote, NewLine = newLine, QuoteMode = quoteMode, EscapeFormulas = escapeFormulas, QuoteOuterSpaces = trim };
        string text;
        if (utf8)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = Utf8CsvWriter.Create(buffer, writerOptions))
            {
                foreach (var row in rows)
                {
                    writer.WriteRow(row);
                }
            }

            text = Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        else
        {
            var builder = new StringBuilder();
            using (var writer = CsvWriter.Create(builder, writerOptions))
            {
                foreach (var row in rows)
                {
                    writer.WriteRow(row);
                }
            }

            text = builder.ToString();
        }

        var expected = rows.Select(row =>
        {
            var values = row.Select(value =>
            {
                var text = utf8 ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(value ?? "")) : value ?? "";
                return escapeFormulas && IsFormula(text) ? "'" + text : text;
            }).ToArray();

            // Without a quote character, a row with one empty value is an empty line, which has no value
            return quote is null && values is [""] ? [] : values;
        }).ToList();

        var readerOptions = new CsvReaderOptions { Separator = separator, Quote = quote, HasHeaderRow = hasHeaderRow, Trim = trim ? CsvTrimOptions.Outer : CsvTrimOptions.None };
        using var reader = CsvReader.Create(new ChunkedTextReader(text, new ChunkSizer((byte)((options >> 1) & 0x1F))), readerOptions);
        var actual = new List<string[]>();
        while (reader.Read())
        {
            actual.Add(reader.Current.ToStringArray());
        }

        var expectedRecords = expected.Skip(hasHeaderRow ? 1 : 0).ToArray();
        FuzzAssert.Equal(Describe(expectedRecords), Describe([.. actual]), "The rows read back are not the rows written; text: " + FuzzAssert.Format(text));
        if (hasHeaderRow && expected.Count > 0)
        {
            FuzzAssert.Equal(Describe([expected[0]]), Describe([[.. reader.Header?.ColumnNames ?? []]]), "The header read back is not the header written; text: " + FuzzAssert.Format(text));
        }
    }

    /// <summary>
    /// <c>dialect, options, rows</c>: <c>dialect</c> picks the separator (bits 0-2), the quote (bits 3-4), the end of line (bits 5-6), and whether
    /// the UTF-8 writer writes the rows (bit 7); <c>options</c> picks the quote mode (bits 0-1), whether formulas are escaped (bit 2), the size of
    /// the buffer (bits 3-6) and whether the values with outer spaces are quoted (bit 7). The writers reject the formulas when they cannot quote the values.
    /// The rows are separated by <c>FF</c> and their values by <c>FE</c>; <c>FD</c> alone is <see langword="null"/>.
    /// The writers write what a reference escaper writes, value by value; the UTF-8 writer writes the same data from the values as UTF-8 bytes, and
    /// the asynchronous methods write the same data to a stream or a text writer.
    /// </summary>
    [FuzzTarget("csv-writer")]
    [FuzzSeedSource(nameof(GetWriterSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(WriterTokens))]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "WriteRowsAsync disposes the writers")]
    internal static void Writer(byte dialect, byte options, ReadOnlySpan<byte> data)
    {
        var separator = WriterSeparators[dialect & 0x07];
        var quote = WriterQuotes[(dialect >> 3) & 0x03];
        var utf8 = (dialect & 0x80) != 0 && separator <= 0x7F && quote is null or <= (char)0x7F;
        var writerOptions = new CsvWriterOptions
        {
            Separator = separator,
            Quote = quote,
            NewLine = EndOfLines[(dialect >> 5) & 0x03],
            QuoteMode = (options & 0x03) switch { 1 => CsvQuoteMode.Always, 2 => CsvQuoteMode.Never, _ => CsvQuoteMode.AsNeeded },
            EscapeFormulas = (options & 0x04) != 0,
            BufferSize = 1 + ((options >> 3) & 0x0F),
            QuoteOuterSpaces = (options & 0x80) != 0,
        };

        if (writerOptions.EscapeFormulas && (quote is null || writerOptions.QuoteMode is CsvQuoteMode.Never))
        {
            try
            {
                using var writer = CsvWriter.Create(new StringBuilder(), writerOptions);
                FuzzAssert.Fail("The writer accepts to escape the formulas without quotes");
            }
            catch (ArgumentException)
            {
            }

            // The rest of the target runs with the values of the input
            writerOptions = writerOptions with { EscapeFormulas = false };
        }

        var rows = new List<string?[]>();
        while (!data.IsEmpty)
        {
            var rowData = FuzzReader.ReadUntil(ref data, 0xFF);
            var values = new List<string?>();
            while (!rowData.IsEmpty)
            {
                var value = FuzzReader.ReadUntil(ref rowData, 0xFE);
                values.Add(value is [0xFD] ? null : FuzzText.Decode(value));
            }

            rows.Add([.. values]);
        }

        string text;
        if (utf8)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = Utf8CsvWriter.Create(buffer, writerOptions))
            {
                foreach (var row in rows)
                {
                    writer.WriteRow(row);
                }
            }

            text = Encoding.UTF8.GetString(buffer.WrittenSpan);

            // The values written as UTF-8 bytes are escaped as the same values written as text
            var bytesBuffer = new ArrayBufferWriter<byte>();
            using (var writer = Utf8CsvWriter.Create(bytesBuffer, writerOptions))
            {
                foreach (var row in rows)
                {
                    foreach (var value in row)
                    {
                        writer.WriteField(Encoding.UTF8.GetBytes(value ?? ""));
                    }

                    writer.EndRow();
                }
            }

            FuzzAssert.Equal(FuzzAssert.Format(text), FuzzAssert.Format(Encoding.UTF8.GetString(bytesBuffer.WrittenSpan)), "The values written as UTF-8 bytes are not written as the same text");

            // The asynchronous methods write the same bytes to a stream
            using var stream = new MemoryStream();
            WriteRowsAsync(Utf8CsvWriter.Create(stream, writerOptions, leaveOpen: true), rows).GetAwaiter().GetResult();
            FuzzAssert.True(buffer.WrittenSpan.SequenceEqual(stream.ToArray()), "The asynchronous methods do not write the same UTF-8 data: " + FuzzAssert.Format(Encoding.UTF8.GetString(stream.ToArray())));
        }
        else
        {
            var builder = new StringBuilder();
            using (var writer = CsvWriter.Create(builder, writerOptions))
            {
                foreach (var row in rows)
                {
                    writer.WriteRow(row);
                }
            }

            text = builder.ToString();

            // The asynchronous methods write the same text to a text writer
            using var textWriter = new StringWriter(CultureInfo.InvariantCulture);
            WriteRowsAsync(CsvWriter.Create(textWriter, writerOptions, leaveOpen: true), rows).GetAwaiter().GetResult();
            FuzzAssert.Equal(FuzzAssert.Format(text), FuzzAssert.Format(textWriter.ToString()), "The asynchronous methods do not write the same text");
        }

        // UTF-8 cannot represent a lone surrogate: the UTF-8 writer writes a replacement character
        var expected = new StringBuilder();
        foreach (var row in rows)
        {
            WriteReferenceRow(expected, [.. row.Select(value => utf8 ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(value ?? "")) : value ?? "")], writerOptions);
        }

        FuzzAssert.Equal(FuzzAssert.Format(expected.ToString()), FuzzAssert.Format(text), "The writer does not write what the reference escaper writes");
    }

    // Writes the rows with WriteRowAsync, or with the values and EndRowAsync, flushes some of them with FlushAsync, and disposes the writer with DisposeAsync
    private static async Task WriteRowsAsync(CsvWriter writer, List<string?[]> rows)
    {
        await using (writer.ConfigureAwait(false))
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (i % 2 is 0)
                {
                    await writer.WriteRowAsync(rows[i]).ConfigureAwait(false);
                }
                else
                {
                    writer.WriteFields(rows[i]);
                    await writer.EndRowAsync().ConfigureAwait(false);
                }

                if (i % 3 is 2)
                {
                    await writer.FlushAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private static async Task WriteRowsAsync(Utf8CsvWriter writer, List<string?[]> rows)
    {
        await using (writer.ConfigureAwait(false))
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (i % 2 is 0)
                {
                    await writer.WriteRowAsync(rows[i]).ConfigureAwait(false);
                }
                else
                {
                    writer.WriteFields(rows[i]);
                    await writer.EndRowAsync().ConfigureAwait(false);
                }

                if (i % 3 is 2)
                {
                    await writer.FlushAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private static string? DescribeException(CsvException? exception) => exception is null ? null : string.Create(CultureInfo.InvariantCulture, $"{exception.Message} {exception.RowIndex} {exception.LineNumber} {exception.Position} {exception.ColumnIndex} {exception.ColumnName}");

    /// <summary>
    /// <c>dialect, options, rows</c>: <c>dialect</c> picks the separator (bits 0-1), the comment character (bits 2-4), the quote (bits 5-6), and whether
    /// the UTF-8 writer writes the rows (bit 7); <c>options</c> picks the quote mode (bits 0-1), whether formulas are escaped (bit 2), whether a number
    /// starts each row (bit 3), the end of line (bits 4-5) and the size of the buffer (the other bits). The rows are encoded as in <see cref="Writer"/>. The
    /// writers reject the dialects they cannot write. They write what a reference escaper writes, and throw for the rows that would be comments when the
    /// values cannot be quoted. Otherwise, the rows read back as they were written: none is read as a comment, and no prefix ends a value.
    /// </summary>
    [FuzzTarget("csv-writer-comment")]
    [FuzzSeedSource(nameof(GetWriterCommentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(WriterCommentTokens))]
    internal static void WriterComment(byte dialect, byte flags, ReadOnlySpan<byte> data)
    {
        var separator = CommentSeparators[dialect & 0x03];
        var comment = CommentCharacters[(dialect >> 2) & 0x07];
        var quote = CommentQuotes[(dialect >> 5) & 0x03];
        var utf8 = (dialect & 0x80) != 0;
        var hasNumber = (flags & 0x08) != 0;
        var newLine = CommentEndOfLines[(flags >> 4) & 0x03];
        var options = new CsvWriterOptions
        {
            Separator = separator,
            CommentCharacter = comment,
            Quote = quote,
            NewLine = newLine,
            QuoteMode = (flags & 0x03) switch { 1 => CsvQuoteMode.Always, 2 => CsvQuoteMode.Never, _ => CsvQuoteMode.AsNeeded },
            EscapeFormulas = (flags & 0x04) != 0,
            BufferSize = 1 + (flags >> 6),
        };

        var canQuote = quote is not null && options.QuoteMode is not CsvQuoteMode.Never;
        var isValid = separator != quote && comment != separator && (comment is null || comment != quote)
            && !newLine.Contains(separator, StringComparison.Ordinal)
            && (quote is null || !newLine.Contains(quote.Value, StringComparison.Ordinal))
            && (comment is null || !newLine.Contains(comment.Value, StringComparison.Ordinal))
            && (canQuote || !options.EscapeFormulas);
        if (!isValid)
        {
            try
            {
                using var writer = CsvWriter.Create(new StringBuilder(), options);
                FuzzAssert.Fail("The writer accepts invalid options");
            }
            catch (ArgumentException)
            {
            }

            return;
        }

        var rows = new List<string[]>();
        while (!data.IsEmpty)
        {
            var rowData = FuzzReader.ReadUntil(ref data, 0xFF);
            var values = new List<string>();
            while (!rowData.IsEmpty)
            {
                var value = FuzzText.Decode(FuzzReader.ReadUntil(ref rowData, 0xFE));
                values.Add(utf8 ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(value)) : value);
            }

            rows.Add([.. values]);
        }

        var builder = new StringBuilder();
        var buffer = new ArrayBufferWriter<byte>();
        var expected = new StringBuilder();
        var expectedRows = new List<string[]>();
        using (var utf16Writer = CsvWriter.Create(builder, options))
        using (var utf8Writer = Utf8CsvWriter.Create(buffer, options))
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var number = 1 - i;
                string[] row = hasNumber ? [number.ToString(CultureInfo.InvariantCulture), .. rows[i]] : rows[i];
                string[] content = [.. row.Select((value, index) => options.EscapeFormulas && !(hasNumber && index is 0) && IsFormula(value) ? "'" + value : value)];
                var isUnquotedComment = !canQuote && comment is not null && content is [[var first, ..], ..] && first == comment;
                try
                {
                    if (hasNumber)
                    {
                        if (utf8)
                        {
                            utf8Writer.WriteField(number);
                        }
                        else
                        {
                            utf16Writer.WriteField(number);
                        }
                    }

                    if (utf8)
                    {
                        utf8Writer.WriteRow(rows[i]);
                    }
                    else
                    {
                        utf16Writer.WriteRow(rows[i]);
                    }

                    FuzzAssert.True(!isUnquotedComment, "The writer writes a row that is a comment");
                }
                catch (CsvException)
                {
                    FuzzAssert.True(isUnquotedComment, "The writer throws for a row that is not a comment");
                    continue;
                }

                WriteReferenceRow(expected, row, options, firstIsText: !hasNumber);
                expectedRows.Add(content);
            }
        }

        var text = utf8 ? Encoding.UTF8.GetString(buffer.WrittenSpan) : builder.ToString();
        FuzzAssert.Equal(FuzzAssert.Format(expected.ToString()), FuzzAssert.Format(text), "The writer does not write what the reference escaper writes");

        // The values that cannot be quoted and the rows that do not end with a line terminator of the readers do not read back
        if (!canQuote || newLine is not ("\n" or "\r\n"))
            return;

        var actual = ReadUtf16(CsvReader.CreateFromString(text, new CsvReaderOptions { Separator = separator, Quote = quote, CommentCharacter = comment, HasHeaderRow = false }));
        FuzzAssert.Equal(Describe([.. expectedRows]), actual, "The rows read back are not the rows written; text: " + FuzzAssert.Format(text));
    }

    /// <summary>
    /// <c>options, values</c>: the records of a type that overrides, ignores and reorders the members of its base type, whose constructor has parameters that
    /// only differ by case, and with nullable members of types that need a converter, are written the same way with the generated metadata and with
    /// reflection, and read back. <c>options</c> picks the header row (bit 0), the converters (bits 1-2), the comment character (bits 3-4) and the case
    /// of the names (bit 5). The ignored members are neither written nor read.
    /// </summary>
    [FuzzTarget("csv-serializer-metadata")]
    [FuzzSeedSource(nameof(GetSerializerMetadataSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(SerializerMetadataTokens))]
    internal static void SerializerMetadata(byte flags, ReadOnlySpan<byte> data)
    {
        var converters = new List<CsvConverter>();
        if ((flags & 0x02) != 0)
        {
            converters.Add(new FuzzNullableOpaqueConverter());
        }

        if ((flags & 0x04) != 0 || converters.Count is 0)
        {
            converters.Add(new FuzzOpaqueConverter());
        }

        var options = new CsvSerializerOptions
        {
            HasHeaderRow = (flags & 0x01) != 0,
            Converters = converters,
            CommentCharacter = ((flags >> 3) & 0x03) switch { 1 => '#', 2 => 'A', 3 => '1', _ => null },
            PropertyNameCaseInsensitive = (flags & 0x20) != 0,
        };

        var records = new List<FuzzDerivedRecord>();
        while (!data.IsEmpty)
        {
            var value = FuzzReader.ReadByte(ref data);
            var text = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0xFF));
            records.Add(new FuzzDerivedRecord(value, value + 1) { Text = text, Opaque = (value & 1) != 0 ? null : new FuzzOpaque(value), Amount = value / 4m, Secret = "secret" });
        }

        // The converters are copied when the options are created
        var converterCount = converters.Count;
        converters.Clear();
        FuzzAssert.Equal(converterCount, options.Converters.Count, "The options keep the list of the caller");

        var generated = new FuzzCsvContext(options).FuzzDerivedRecord;
        var reflection = options.GetTypeInfo<FuzzDerivedRecord>();
        var csv = CsvSerializer.Serialize(records, generated);
        FuzzAssert.Equal(csv, CsvSerializer.Serialize(records, reflection), "The generated metadata and the reflection write different text");
        FuzzAssert.True(generated.Properties.All(property => property.MemberName is not "Secret"), "The ignored member is a column");

        var expected = string.Join("\n", records.Select(record => Describe(record, utf8: false)));
        var expectedUtf8 = string.Join("\n", records.Select(record => Describe(record, utf8: true)));
        foreach (var typeInfo in new[] { generated, reflection })
        {
            FuzzAssert.Equal(expected, string.Join("\n", CsvSerializer.Deserialize(csv, typeInfo).Select(record => Describe(record, utf8: false))), "The records read back are not the records written; text: " + FuzzAssert.Format(csv));
            FuzzAssert.Equal(expectedUtf8, string.Join("\n", CsvSerializer.Deserialize(CsvSerializer.SerializeToUtf8Bytes(records, typeInfo), typeInfo).Select(record => Describe(record, utf8: true))), "The UTF-8 records read back are not the records written");
        }

        // The ignored member is not read either
        if (options.HasHeaderRow && options.CommentCharacter is null)
        {
            foreach (var typeInfo in new[] { generated, reflection })
            {
                FuzzAssert.True(CsvSerializer.Deserialize("Secret\nx", typeInfo) is [{ Secret: null }], "The ignored member is read");
            }
        }

        static string Describe(FuzzDerivedRecord record, bool utf8)
        {
            var text = record.Text ?? "";
            return string.Create(CultureInfo.InvariantCulture, $"{record.A} {record.a} {record.Opaque?.Value} {record.Amount:0.00} {FuzzText.Escape(utf8 ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)) : text)}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWriterCommentSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            var data = new List<byte> { (byte)(((index % 4) << 2) | (index % 3 is 0 ? 0x80 : 0)), (byte)((index % 2) | (index % 5 is 0 ? 0x04 : 0) | ((index % 2) << 4)) };
            AddRows(data, text);
            yield return ("writer-comment-" + name, data.ToArray());
            index++;
        }

        // Every dialect, with values that start a comment, a formula and a quoted value
        for (var dialect = 0; dialect < 256; dialect++)
        {
            foreach (var flags in (byte[])[0x00, 0x04, 0x06, 0x09, 0x0C, 0x25, 0x36])
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"writer-comment-{dialect}-{flags}"), [(byte)dialect, flags, .. "#a"u8, 0xFE, .. "#b"u8, 0xFF, .. "=1"u8, 0xFE, .. "-é"u8, 0xFF, .. "'#"u8, 0xFF, 0xFF, .. "1"u8, 0xFE, 0xFE, .. "a"u8]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSerializerMetadataSeeds()
    {
        for (var flags = 0; flags < 64; flags++)
        {
            yield return ("serializer-metadata-" + flags.ToString(CultureInfo.InvariantCulture), [(byte)flags, 1, .. "a"u8, 0xFF, 2, .. "#b,c"u8, 0xFF, 16, .. "A\""u8, 0xFF, 255]);
        }
    }

    // The characters that start a formula, and their full-width forms
    private static bool IsFormula(string value) => value.Length > 0 && "=+-@\t\r\n\uFF1D\uFF0B\uFF0D\uFF20".Contains(value[0], StringComparison.Ordinal);

    // Quotes a value that contains the separator, the quote, a line terminator or a character of the new line, an escaped formula when the apostrophe of
    // its prefix is one of these characters, a text that contains a separator of the spreadsheets when the formulas are escaped, a first value that starts
    // with the comment character, a value with outer spaces when the options ask for it, a byte order mark at the start of the data, or every value with
    // Always; doubles the quotes, the prefix included; prefixes an escaped formula with an apostrophe; and quotes a row that has a single empty value,
    // which would read as an empty line
    private static void WriteReferenceRow(StringBuilder output, string[] row, CsvWriterOptions options, bool firstIsText = true)
    {
        var canQuote = options.Quote.HasValue && options.QuoteMode is not CsvQuoteMode.Never;
        var quote = options.Quote.GetValueOrDefault();
        for (var i = 0; i < row.Length; i++)
        {
            var value = row[i];
            if (i > 0)
            {
                output.Append(options.Separator);
            }

            var isText = i > 0 || firstIsText;
            var formula = options.EscapeFormulas && isText && IsFormula(value);
            var content = (formula ? "'" : "") + value;
            var startsComment = i is 0 && content.Length > 0 && content[0] == options.CommentCharacter;
            var prefixIsSpecial = formula && (quote is '\'' || options.Separator is '\'' || options.NewLine.Contains('\'', StringComparison.Ordinal));
            var hasOtherSeparator = options.EscapeFormulas && isText && value.AsSpan().ContainsAny(',', ';', '\t');
            var hasOuterSpaces = options.QuoteOuterSpaces && value is [' ', ..] or [.., ' '];
            var isByteOrderMark = output.Length is 0 && value is ['\uFEFF', ..];
            var needsQuotes = canQuote && (options.QuoteMode is CsvQuoteMode.Always || startsComment || prefixIsSpecial || hasOtherSeparator || hasOuterSpaces || isByteOrderMark || value.Contains(options.Separator, StringComparison.Ordinal) || value.Contains(quote, StringComparison.Ordinal) || value.AsSpan().ContainsAny('\r', '\n') || value.AsSpan().ContainsAny(options.NewLine));
            if (needsQuotes)
            {
                output.Append(quote).Append(content.Replace(quote.ToString(), new string(quote, 2), StringComparison.Ordinal)).Append(quote);
            }
            else
            {
                output.Append(content);
            }
        }

        if (row is [""] && canQuote && options.QuoteMode is not CsvQuoteMode.Always)
        {
            output.Append(quote, 2);
        }

        output.Append(options.NewLine);
    }

    /// <summary>
    /// <c>records</c>: the records are separated by <c>FF</c>; each gives the values of the members of <see cref="FuzzRecord"/>. The serializer writes
    /// the same text with the generated metadata and with reflection, and the text reads back as the records, as UTF-16 and as UTF-8. The UTF-8
    /// bytes returned by <see cref="CsvSerializer.SerializeToUtf8Bytes{T}(IEnumerable{T}, CsvTypeInfo{T})"/> are the bytes written to a stream.
    /// <c>SerializeAsync</c> writes the same data from a sequence and from an asynchronous sequence, and the overloads that read a
    /// <see cref="TextReader"/> or a <see cref="Stream"/>, synchronously and asynchronously, read the records back (see <see cref="CheckDeserializeOverloads"/>).
    /// </summary>
    [FuzzTarget("csv-serializer-roundtrip")]
    [FuzzSeedSource(nameof(GetSerializerRoundTripSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SerializerRoundTrip(ReadOnlySpan<byte> data)
    {
        var records = new List<FuzzRecord>();
        while (!data.IsEmpty)
        {
            records.Add(CreateRecord(FuzzReader.ReadUntil(ref data, 0xFF)));
        }

        var typeInfo = FuzzCsvContext.Default.FuzzRecord;
        var text = CsvSerializer.Serialize(records, typeInfo);
        FuzzAssert.Equal(text, CsvSerializer.Serialize(records), "The generated metadata and the reflection write different text");

        // A small buffer keeps the text in many chunks, of growing sizes, before the string is created
        FuzzAssert.Equal(text, CsvSerializer.Serialize(records, SmallBufferSerializerOptions), "The text written in chunks is not the text written in one buffer");

        var expected = string.Join('\n', records.Select(Describe));
        var result = CsvSerializer.Deserialize(text, typeInfo);
        FuzzAssert.True(result.TrueForAll(record => record.Text is not null && record.Bytes is not null), "An empty value is read as null");
        FuzzAssert.Equal(expected, string.Join('\n', result.Select(Describe)), "The records read back are not the records written; text: " + FuzzAssert.Format(text));

        using var stream = new MemoryStream();
        CsvSerializer.Serialize(stream, records, typeInfo);
        FuzzAssert.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)), Encoding.UTF8.GetString(stream.ToArray()), "The UTF-8 data is not the UTF-16 text");

        // Without a target, the bytes are kept in chunks, of growing sizes with a small buffer, before the array is created
        var utf8 = stream.ToArray();
        FuzzAssert.True(utf8.AsSpan().SequenceEqual(CsvSerializer.SerializeToUtf8Bytes(records, typeInfo)), "The UTF-8 bytes are not the data written to a stream");
        FuzzAssert.True(utf8.AsSpan().SequenceEqual(CsvSerializer.SerializeToUtf8Bytes(records)), "The generated metadata and the reflection write different UTF-8 bytes");
        FuzzAssert.True(utf8.AsSpan().SequenceEqual(CsvSerializer.SerializeToUtf8Bytes(records, SmallBufferSerializerOptions)), "The UTF-8 bytes written in chunks are not the bytes written in one buffer");
        stream.Position = 0;
        var utf8Expected = string.Join('\n', records.Select(record => Describe(record, utf8: true)));
        FuzzAssert.Equal(utf8Expected, string.Join('\n', CsvSerializer.Deserialize(stream, typeInfo).Select(record => Describe(record, utf8: true))), "The records read back from UTF-8 are not the records written");

        // The asynchronous methods write the same data, from a sequence and from an asynchronous sequence, with a buffer that is flushed once or often
        foreach (var info in new[] { typeInfo, SmallBufferCsvContext.FuzzRecord })
        {
            FuzzAssert.Equal(text, SerializeToString(textWriter => CsvSerializer.SerializeAsync(textWriter, records, info)), "SerializeAsync does not write the text of Serialize");
            FuzzAssert.Equal(text, SerializeToString(textWriter => CsvSerializer.SerializeAsync(textWriter, ToAsyncEnumerable(records), info)), "SerializeAsync does not write the text of Serialize from an asynchronous sequence");
            FuzzAssert.True(utf8.AsSpan().SequenceEqual(SerializeToBytes(utf8Stream => CsvSerializer.SerializeAsync(utf8Stream, records, info))), "SerializeAsync does not write the UTF-8 data of Serialize");
            FuzzAssert.True(utf8.AsSpan().SequenceEqual(SerializeToBytes(utf8Stream => CsvSerializer.SerializeAsync(utf8Stream, ToAsyncEnumerable(records), info))), "SerializeAsync does not write the UTF-8 data of Serialize from an asynchronous sequence");
        }

        CheckDeserializeOverloads(text, (byte)records.Count, typeInfo);

        static string SerializeToString(Func<TextWriter, Task> serialize)
        {
            using var textWriter = new StringWriter(CultureInfo.InvariantCulture);
            serialize(textWriter).GetAwaiter().GetResult();
            return textWriter.ToString();
        }

        static byte[] SerializeToBytes(Func<Stream, Task> serialize)
        {
            using var utf8Stream = new MemoryStream();
            serialize(utf8Stream).GetAwaiter().GetResult();
            return utf8Stream.ToArray();
        }
    }

    // Produces the records asynchronously, completing every other one on another thread
    private static async IAsyncEnumerable<T> ToAsyncEnumerable<T>(IEnumerable<T> values)
    {
        var index = 0;
        foreach (var value in values)
        {
            if (index++ % 2 is 1)
            {
                await Task.Yield();
            }

            yield return value;
        }
    }

    /// <summary>
    /// The overloads that read a <see cref="TextReader"/> or a UTF-8 <see cref="Stream"/>, whose reads return chunks of the data that complete
    /// asynchronously, read the records that <see cref="CsvSerializer.Deserialize{T}(string, CsvTypeInfo{T})"/> reads, or throw the same exception, at
    /// the same position. <see cref="CsvSerializer.DeserializeAsync{T}(TextReader, CsvTypeInfo{T}, CancellationToken)"/> returns the list of
    /// <see cref="CsvSerializer.Deserialize{T}(TextReader, CsvTypeInfo{T})"/>, and the asynchronous enumeration returns the records of the enumeration
    /// before the exception.
    /// </summary>
    private static void CheckDeserializeOverloads(string text, byte chunks, CsvTypeInfo<FuzzRecord> typeInfo)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Check(
            "text",
            () => CsvSerializer.Deserialize(text, typeInfo),
            () => CsvSerializer.DeserializeAsync(new ChunkedTextReader(text, new ChunkSizer(chunks)), typeInfo).GetAwaiter().GetResult(),
            () => CsvSerializer.DeserializeEnumerable(new ChunkedTextReader(text, new ChunkSizer(chunks)), typeInfo),
            () => CsvSerializer.DeserializeAsyncEnumerable(new ChunkedTextReader(text, new ChunkSizer(chunks)), typeInfo).ToBlockingEnumerable());

        // UTF-8 cannot represent a lone surrogate: the UTF-8 data is read with replacement characters
        Check(
            "UTF-8 data",
            () => CsvSerializer.Deserialize(new MemoryStream(bytes), typeInfo),
            () => CsvSerializer.DeserializeAsync(new ChunkedStream(bytes, new ChunkSizer(chunks)), typeInfo).GetAwaiter().GetResult(),
            () => CsvSerializer.DeserializeEnumerable(new ChunkedStream(bytes, new ChunkSizer(chunks)), typeInfo),
            () => CsvSerializer.DeserializeAsyncEnumerable(new ChunkedStream(bytes, new ChunkSizer(chunks)), typeInfo).ToBlockingEnumerable());

        static void Check(string source, Func<IEnumerable<FuzzRecord>> deserialize, Func<IEnumerable<FuzzRecord>> deserializeAsync, Func<IEnumerable<FuzzRecord>> enumerate, Func<IEnumerable<FuzzRecord>> enumerateAsync)
        {
            var expected = DeserializeAll(deserialize);
            FuzzAssert.Equal(expected, DeserializeAll(deserializeAsync), "DeserializeAsync does not read the records of Deserialize from the " + source);

            var enumerated = DeserializeAll(enumerate);
            FuzzAssert.Equal(enumerated, DeserializeAll(enumerateAsync), "DeserializeAsyncEnumerable does not read the records of DeserializeEnumerable from the " + source);
            if (expected.Exception is null)
            {
                FuzzAssert.Equal(expected, enumerated, "DeserializeEnumerable does not read the records of Deserialize from the " + source);
            }
            else
            {
                FuzzAssert.Equal(expected.Exception, enumerated.Exception, "DeserializeEnumerable does not throw the exception of Deserialize from the " + source);
            }
        }

        // The records read before the exception, and the exception
        static (string Records, string? Exception) DeserializeAll(Func<IEnumerable<FuzzRecord>> deserialize)
        {
            var records = new StringBuilder();
            try
            {
                foreach (var record in deserialize())
                {
                    records.Append(Describe(record)).Append('\n');
                }
            }
            catch (CsvException ex)
            {
                return (records.ToString(), DescribeException(ex));
            }

            return (records.ToString(), null);
        }
    }

    /// <summary>
    /// <c>text</c>: the serializer reads the text as <see cref="FuzzRecord"/> records with the generated metadata and with reflection, as UTF-16 and as
    /// UTF-8, with and without pooling the strings. It throws only <see cref="CsvException"/>, and the readings give the same records or all throw. The
    /// overloads that read a <see cref="TextReader"/> or a <see cref="Stream"/>, synchronously and asynchronously, agree (see
    /// <see cref="CheckDeserializeOverloads"/>).
    /// </summary>
    [FuzzTarget("csv-deserialize")]
    [FuzzSeedSource(nameof(GetDeserializeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Deserialize(string text)
    {
        var generated = TryDeserialize(() => CsvSerializer.Deserialize(text, FuzzCsvContext.Default.FuzzRecord));
        var reflection = TryDeserialize(() => CsvSerializer.Deserialize<FuzzRecord>(text));
        FuzzAssert.Equal(generated, reflection, "The generated metadata and the reflection read different records");
        FuzzAssert.Equal(generated, TryDeserialize(() => CsvSerializer.Deserialize(text, PooledCsvContext.FuzzRecord)), "Pooling the strings with the generated metadata reads different records");
        FuzzAssert.Equal(reflection, TryDeserialize(() => CsvSerializer.Deserialize<FuzzRecord>(text, PooledSerializerOptions)), "Pooling the strings with the reflection reads different records");

        var bytes = Encoding.UTF8.GetBytes(text);
        var expectedUtf8 = TryDeserialize(() => CsvSerializer.Deserialize(Encoding.UTF8.GetString(bytes), FuzzCsvContext.Default.FuzzRecord));
        var actualUtf8 = TryDeserialize(() => CsvSerializer.Deserialize(new MemoryStream(bytes), FuzzCsvContext.Default.FuzzRecord));
        FuzzAssert.Equal(expectedUtf8, actualUtf8, "Reading UTF-8 data gives different records");
        FuzzAssert.Equal(actualUtf8, TryDeserialize(() => CsvSerializer.Deserialize(new MemoryStream(bytes), PooledCsvContext.FuzzRecord)), "Pooling the strings of UTF-8 data reads different records");
        FuzzAssert.Equal(actualUtf8, TryDeserialize(() => CsvSerializer.Deserialize<FuzzRecord>(bytes, PooledSerializerOptions)), "Pooling the strings of UTF-8 data with the reflection reads different records");

        CheckDeserializeOverloads(text, (byte)text.Length, FuzzCsvContext.Default.FuzzRecord);
    }

    /// <summary>
    /// <c>flags, text</c>: <c>flags</c> sets <see cref="CsvSerializerOptions.ValidateColumnCount"/> (bit 0), <see cref="CsvSerializerOptions.MissingColumnHandling"/>
    /// (bit 2), <see cref="CsvSerializerOptions.UnmappedColumnHandling"/> (bit 3), a small maximum column count (bit 4) and the trimming of the values
    /// (bit 5). The generated metadata, the reflection, the UTF-8 path and the parallel conversion read the same records. A record is read only when the
    /// checks of the options accept it: the reader gives the number of columns and the names. A list of names is never the value of the enumeration, which
    /// does not have the <see cref="FlagsAttribute"/>.
    /// </summary>
    [FuzzTarget("csv-deserialize-options")]
    [FuzzSeedSource(nameof(GetDeserializeOptionsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DeserializeOptions(byte flags, string text)
    {
        // UTF-8 cannot represent a lone surrogate
        var bytes = Encoding.UTF8.GetBytes(text);
        text = Encoding.UTF8.GetString(bytes);
        var options = CreateOptions(flags, maxDegreeOfParallelism: 1);
        var parallelOptions = CreateOptions(flags, maxDegreeOfParallelism: 2);
        static CsvSerializerOptions CreateOptions(byte flags, int maxDegreeOfParallelism) => new()
        {
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
            ValidateColumnCount = (flags & 0x01) != 0,
            MissingColumnHandling = (flags & 0x04) != 0 ? CsvMissingColumnHandling.Throw : CsvMissingColumnHandling.Ignore,
            UnmappedColumnHandling = (flags & 0x08) != 0 ? CsvUnmappedColumnHandling.Throw : CsvUnmappedColumnHandling.Ignore,
            MaxColumnCount = (flags & 0x10) != 0 ? 7 : CsvReaderOptions.DefaultMaxColumnCount,
            Trim = (flags & 0x20) != 0 ? CsvTrimOptions.Outer : CsvTrimOptions.None,
        };

        var typeInfo = new FuzzCsvContext(options).FuzzRecord;
        List<FuzzRecord>? records = null;
        var expected = TryDeserialize(() => records = CsvSerializer.Deserialize(text, typeInfo));
        FuzzAssert.Equal(expected, TryDeserialize(() => CsvSerializer.Deserialize<FuzzRecord>(text, options)), "The generated metadata and the reflection read different records");
        FuzzAssert.Equal(expected, TryDeserialize(() => CsvSerializer.Deserialize(new MemoryStream(bytes), typeInfo)), "Reading UTF-8 data gives different records");
        FuzzAssert.Equal(expected, TryDeserialize(() => CsvSerializer.Deserialize(text, new FuzzCsvContext(parallelOptions).FuzzRecord)), "Converting the records in parallel gives different records");
        if (records is null)
            return;

        using var reader = CsvReader.CreateFromString(text, new CsvReaderOptions { Trim = options.Trim, SkipEmptyLines = true });
        var count = 0;
        while (reader.Read())
        {
            FuzzAssert.True(!options.ValidateColumnCount || reader.Current.ColumnCount == reader.Header!.ColumnNames.Count, "The number of columns of a record is not checked");
            FuzzAssert.True(reader.Current.ColumnCount <= options.MaxColumnCount, "The maximum number of columns is not checked");

            // The serializer can read any of the columns when several ones have this name
            if (reader.Header!.ColumnNames.Count(name => name is "Kind") is 1 && reader.Current.TryGetField("Kind", out var kind))
            {
                FuzzAssert.True(!kind.Span.Contains(','), "A list of names is read as a value of the enumeration");
            }

            count++;
        }

        FuzzAssert.Equal(records.Count, count, "The serializer does not read every record");
        if (reader.Header is { } header)
        {
            string[] names = ["Text", "Number", "Ratio", "Kind", "Date", "Flag", "bytes"];
            FuzzAssert.True(options.MissingColumnHandling is CsvMissingColumnHandling.Ignore || names.All(header.ColumnNames.Contains), "A missing column is not reported");
            FuzzAssert.True(options.UnmappedColumnHandling is CsvUnmappedColumnHandling.Ignore || header.ColumnNames.All(names.Contains), "An unmapped column is not reported");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDeserializeOptionsSeeds()
    {
        const string Header = "Text,Number,Ratio,Kind,Date,Flag,bytes";
        string[] texts =
        [
            Header, Header + "\r\n", "Text", Header + ",Other\n", Header + "\nabc,1,1.5,First,2026-11-21,true,AQID", Header + "\nabc,1", Header + "\n,0,,5,,false,", Header + "\n,0,,\"First,Second\",,false,",
            Header + "\n a , 1 ,,none,,true, ", Header + "\n,0,,None,,false,,x", "Kind\n2\n+1\n",
        ];

        for (var i = 0; i < texts.Length; i++)
        {
            foreach (var flags in (byte[])[0x00, 0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x3F])
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"deserialize-options-{i}-{flags}"), [flags], texts[i]);
            }
        }
    }

    private static string TryDeserialize(Func<List<FuzzRecord>> deserialize)
    {
        try
        {
            return string.Join("\n", deserialize().Select(Describe));
        }
        catch (CsvException)
        {
            return "CsvException";
        }
    }

    /// <summary>
    /// <c>text</c>: the fast parsers of the round-trip date and time format accept a subset of what the parsers of the BCL accept, and return the same
    /// values, from UTF-16 and from UTF-8.
    /// </summary>
    [FuzzTarget("csv-iso8601")]
    [FuzzSeedSource(nameof(GetIso8601Seeds))]
    [FuzzDictionary(nameof(ParseIso8601Tokens))]
    internal static void ParseIso8601(string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        var invariant = CultureInfo.InvariantCulture;
        try
        {
            if (Serialization.Converters.Iso8601.TryParse(text, out DateTime dateTime))
            {
                var expected = DateTime.Parse(text, invariant, DateTimeStyles.RoundtripKind);
                FuzzAssert.Equal((expected, expected.Kind), (dateTime, dateTime.Kind), "The DateTime is not the DateTime of the BCL");
            }

            if (Serialization.Converters.Iso8601.TryParse(utf8, out DateTime utf8DateTime))
            {
                var expected = DateTime.Parse(text, invariant, DateTimeStyles.RoundtripKind);
                FuzzAssert.Equal((expected, expected.Kind), (utf8DateTime, utf8DateTime.Kind), "The UTF-8 DateTime is not the DateTime of the BCL");
            }

            if (Serialization.Converters.Iso8601.TryParse(text, out DateTimeOffset offset))
            {
                var expected = DateTimeOffset.Parse(text, invariant, DateTimeStyles.None);
                FuzzAssert.Equal((expected, expected.Offset), (offset, offset.Offset), "The DateTimeOffset is not the DateTimeOffset of the BCL");
            }

            if (Serialization.Converters.Iso8601.TryParse(utf8, out DateTimeOffset utf8Offset))
            {
                var expected = DateTimeOffset.Parse(text, invariant, DateTimeStyles.None);
                FuzzAssert.Equal((expected, expected.Offset), (utf8Offset, utf8Offset.Offset), "The UTF-8 DateTimeOffset is not the DateTimeOffset of the BCL");
            }

            if (Serialization.Converters.Iso8601.TryParse(text.AsSpan(), out DateOnly date))
            {
                FuzzAssert.Equal(DateOnly.ParseExact(text, "O", invariant), date, "The DateOnly is not the DateOnly of the BCL");
            }

            if (Serialization.Converters.Iso8601.TryParse(text.AsSpan(), out TimeOnly time))
            {
                FuzzAssert.Equal(TimeOnly.Parse(text, invariant), time, "The TimeOnly is not the TimeOnly of the BCL");
            }
        }
        catch (FormatException ex)
        {
            FuzzAssert.Fail("The BCL rejects a value the fast parser accepts: " + FuzzAssert.Format(text) + " " + ex.Message);
        }
    }

    /// <summary>
    /// The fast parser of the decimal converter accepts a subset of what <see cref="decimal.Parse(string, IFormatProvider?)"/> accepts, and gives the
    /// same values, with the same scale and sign, in UTF-16 and in UTF-8. The fast formatter, and the writers, write the value made of the first 13 bytes
    /// as <see cref="decimal.ToString(IFormatProvider?)"/> does.
    /// </summary>
    [FuzzTarget("csv-decimal")]
    [FuzzSeedSource(nameof(GetDecimalSeeds))]
    [FuzzDictionary(nameof(ParseDecimalTokens))]
    internal static void ParseDecimal(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 13)
        {
            var value = new decimal(BinaryPrimitives.ReadInt32LittleEndian(data), BinaryPrimitives.ReadInt32LittleEndian(data[4..]), (data[12] & 0x80) != 0 ? BinaryPrimitives.ReadInt32LittleEndian(data[8..]) : 0, (data[12] & 0x40) != 0, (byte)((data[12] & 0x3F) % 29));
            var expectedText = value.ToString(CultureInfo.InvariantCulture);
            Span<char> chars = stackalloc char[64];
            Span<byte> bytes = stackalloc byte[64];
            if (Serialization.Converters.DecimalCsvConverter.TryFormatPlain(value, chars, out var charsWritten, out _))
            {
                FuzzAssert.Equal(expectedText, chars[..charsWritten].ToString(), "The decimal is not written as the BCL writes it");
                FuzzAssert.True(Serialization.Converters.DecimalCsvConverter.TryFormatPlain(value, bytes, out var bytesWritten, out _), "The UTF-8 formatter does not handle a value the UTF-16 formatter handles");
                FuzzAssert.Equal(expectedText, Encoding.UTF8.GetString(bytes[..bytesWritten]), "The decimal is not written in UTF-8 as the BCL writes it");
            }

            // The writers write decimals with the fast formatter in the default format of the invariant culture, in a buffer that grows
            var builder = new StringBuilder();
            var buffer = new ArrayBufferWriter<byte>();
            var writerOptions = new CsvWriterOptions { NewLine = "\n", BufferSize = 1 };
            using (var writer = CsvWriter.Create(builder, writerOptions))
            using (var utf8Writer = Utf8CsvWriter.Create(buffer, writerOptions))
            {
                writer.WriteField(value);
                writer.WriteField(value);
                writer.EndRow();
                utf8Writer.WriteField(value);
                utf8Writer.WriteField(value);
                utf8Writer.EndRow();
            }

            FuzzAssert.Equal(expectedText + "," + expectedText + "\n", builder.ToString(), "The writer does not write the decimal as the BCL writes it");
            FuzzAssert.Equal(expectedText + "," + expectedText + "\n", Encoding.UTF8.GetString(buffer.WrittenSpan), "The UTF-8 writer does not write the decimal as the BCL writes it");
        }

        var text = FuzzText.Decode(data);
        var utf8 = Encoding.UTF8.GetBytes(text);
        var parsed = Serialization.Converters.DecimalCsvConverter.TryParsePlain(text.AsSpan(), out var result);
        var utf8Parsed = Serialization.Converters.DecimalCsvConverter.TryParsePlain((ReadOnlySpan<byte>)utf8, out var utf8Result);
        FuzzAssert.Equal(parsed, utf8Parsed, "The UTF-16 and UTF-8 fast parsers disagree");
        if (parsed)
        {
            if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var expected))
                FuzzAssert.Fail("The BCL rejects a value the fast parser accepts: " + FuzzAssert.Format(text));

            FuzzAssert.Equal(Describe(expected), Describe(result), "The decimal is not the decimal of the BCL");
            FuzzAssert.Equal(Describe(expected), Describe(utf8Result), "The UTF-8 decimal is not the decimal of the BCL");
        }

        static string Describe(decimal value) => string.Join(',', decimal.GetBits(value));
    }

    /// <summary>
    /// <c>mode, value</c>: when bit 0 of <c>mode</c> is set and <c>value</c> has 8 bytes, they are a double, written with its shortest text or with
    /// up to 15 decimals (bits 1-4); otherwise <c>value</c> is the text. The fast parsers of <see cref="int"/> and <see cref="long"/> agree
    /// in UTF-16 and UTF-8, and give the value of the BCL; the texts of doubles check that they are rejected or parsed as the BCL parses them.
    /// </summary>
    [FuzzTarget("csv-numbers")]
    [FuzzSeedSource(nameof(GetNumberSeeds))]
    [FuzzDictionary(nameof(ParseNumbersTokens))]
    internal static void ParseNumbers(byte mode, ReadOnlySpan<byte> data)
    {
        string text;
        if ((mode & 1) != 0 && data.Length >= 8)
        {
            var number = BinaryPrimitives.ReadDoubleLittleEndian(data);
            var decimals = (mode >> 1) & 0x0F;
            text = decimals == 0 ? number.ToString("R", CultureInfo.InvariantCulture) : number.ToString("F" + Math.Min(decimals, 15).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }
        else
        {
            text = FuzzText.Decode(data);
        }

        var utf8 = Encoding.UTF8.GetBytes(text);
        Check<int>(text, utf8, value => value.ToString(CultureInfo.InvariantCulture));
        Check<long>(text, utf8, value => value.ToString(CultureInfo.InvariantCulture));

        static void Check<T>(string text, byte[] utf8, Func<T, string> describe)
            where T : ISpanParsable<T>
        {
            var invariant = CultureInfo.InvariantCulture;
            var parsed = Serialization.Converters.PlainNumberParser.TryParse<char, T>(text, invariant, out var result);
            var utf8Parsed = Serialization.Converters.PlainNumberParser.TryParse<byte, T>(utf8, invariant, out var utf8Result);
            FuzzAssert.Equal(parsed, utf8Parsed, "The UTF-16 and UTF-8 fast parsers disagree: " + typeof(T).Name);
            if (!parsed)
                return;

            if (!T.TryParse(text, invariant, out var expected))
                FuzzAssert.Fail("The BCL rejects a value the fast parser accepts: " + typeof(T).Name + " " + FuzzAssert.Format(text));

            FuzzAssert.Equal(describe(expected), describe(result), "The number is not the number of the BCL: " + typeof(T).Name);
            FuzzAssert.Equal(describe(expected), describe(utf8Result), "The UTF-8 number is not the number of the BCL: " + typeof(T).Name);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds()
    {
        string[] values = ["0", "-0", "0.0", "-0.00", "007", "1.5", "-123.45", "0.1", "999999999", "1234567890", "2147483648", "-2147483648", "999999999999999999", "9223372036854775808", "999999999999999", "9999999999999999", "0.123456789012345", "12345678.9012345", "9007199254740993", "1.", ".5", "1e3", "+1", " 1", "1,000", "NaN"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText("number-" + i.ToString(CultureInfo.InvariantCulture), [0], values[i]);
        }

        double[] doubles = [0.1, 123.456, -42.5, 1e-7, 1e22, 6.02214076e23, double.Epsilon, double.MaxValue, -0.0, 23.4];
        for (var i = 0; i < doubles.Length; i++)
        {
            var bytes = new byte[9];
            bytes[0] = (byte)(1 | ((i % 8) << 1));
            BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(1), doubles[i]);
            yield return ("double-" + i.ToString(CultureInfo.InvariantCulture), bytes);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDecimalSeeds()
    {
        string[] values = ["0", "-0", "1.50", "-123.45", "007", "123456789012345678", "-12345678901234567.8", "1234567890123456789", "0.000000000000000001", "1.", ".5", "1e3", "1,000"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText("decimal-" + i.ToString(CultureInfo.InvariantCulture), values[i]);
        }
    }

    /// <summary>
    /// The fast parser of <see cref="double"/>, <see cref="float"/> and <see cref="Half"/> values accepts a subset of what the BCL accepts with the
    /// invariant culture, and gives the same values, with the same sign, in UTF-16 and in UTF-8. The data is read as text, and its first bytes as the
    /// bits of a value, written as the BCL writes it, so that the values around the limits of the fast path are covered. The fast formatter of
    /// <see cref="double"/> values writes the text of the BCL for this value, and for the value rounded to a few decimals, and the formatter of
    /// <see cref="float"/> values for the float of the first 4 bytes.
    /// </summary>
    [FuzzTarget("csv-floating-point")]
    [FuzzSeedSource(nameof(GetFloatingPointSeeds))]
    [FuzzDictionary(nameof(ParseFloatingPointTokens))]
    internal static void ParseFloatingPoint(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8)
        {
            var number = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(data));
            var decimals = (data[0] & 0x7).ToString(CultureInfo.InvariantCulture);
            CheckFloatingPoint<double>(number.ToString("R", CultureInfo.InvariantCulture));
            CheckFloatingPoint<double>(number.ToString("F" + decimals, CultureInfo.InvariantCulture));
            CheckFloatingPoint<double>(number.ToString("E" + decimals, CultureInfo.InvariantCulture));
            CheckFormat(number);
            CheckFormat(Math.Round(number % 1e9, data[0] & 0x7, MidpointRounding.ToEven));

            var single = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(data));
            CheckFloatingPoint<float>(single.ToString("R", CultureInfo.InvariantCulture));
            CheckFloatingPoint<float>(single.ToString("F" + decimals, CultureInfo.InvariantCulture));
            CheckFormat(single);

            var half = BitConverter.Int16BitsToHalf(BinaryPrimitives.ReadInt16LittleEndian(data));
            CheckFloatingPoint<Half>(half.ToString("R", CultureInfo.InvariantCulture));
            CheckFloatingPoint<Half>(half.ToString("F" + decimals, CultureInfo.InvariantCulture));
        }

        var text = FuzzText.Decode(data);
        CheckFloatingPoint<double>(text);
        CheckFloatingPoint<float>(text);
        CheckFloatingPoint<Half>(text);
    }

    // The fast formatter of doubles writes the text of the BCL, in UTF-16 and UTF-8, when it handles a value
    private static void CheckFormat(double value)
    {
        Span<char> chars = stackalloc char[64];
        Span<byte> bytes = stackalloc byte[64];
        var handled = Internals.InvariantFloatingPoint.TryFormat(value, chars, out var written, out var tooSmall);
        FuzzAssert.Equal(handled, Internals.InvariantFloatingPoint.TryFormat(value, bytes, out var bytesWritten, out _), "The UTF-16 and UTF-8 formatters disagree on " + value.ToString("R", CultureInfo.InvariantCulture));
        if (handled)
        {
            // .NET 10 writes 2^-25 with 16 digits that do not parse back to it: the fast path writes the 17 digits of .NET 11
            var expected = Math.Abs(value) == Math.ScaleB(1, -25) ? value.ToString("G17", CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
            FuzzAssert.False(tooSmall, "The destination is too small for " + expected);
            FuzzAssert.Equal(expected, chars[..written].ToString(), "The text is not the text of the BCL");
            FuzzAssert.Equal(expected, Encoding.UTF8.GetString(bytes[..bytesWritten]), "The UTF-8 text is not the text of the BCL");
        }
    }

    // The fast formatter of floats writes the text of the BCL, in UTF-16 and UTF-8, when it handles a value: the zeros and every normal value
    private static void CheckFormat(float value)
    {
        Span<char> chars = stackalloc char[64];
        Span<byte> bytes = stackalloc byte[64];
        var handled = Internals.InvariantFloatingPoint.TryFormat(value, chars, out var written, out var tooSmall);
        FuzzAssert.Equal(handled, Internals.InvariantFloatingPoint.TryFormat(value, bytes, out var bytesWritten, out _), "The UTF-16 and UTF-8 formatters disagree on " + value.ToString("R", CultureInfo.InvariantCulture));
        FuzzAssert.Equal(float.IsNormal(value) || value == 0, handled, "The formatter of floats does not handle " + value.ToString("R", CultureInfo.InvariantCulture));
        if (handled)
        {
            var expected = value.ToString(CultureInfo.InvariantCulture);
            FuzzAssert.False(tooSmall, "The destination is too small for " + expected);
            FuzzAssert.Equal(expected, chars[..written].ToString(), "The text is not the text of the BCL");
            FuzzAssert.Equal(expected, Encoding.UTF8.GetString(bytes[..bytesWritten]), "The UTF-8 text is not the text of the BCL");
        }
    }

    private static void CheckFloatingPoint<T>(string text)
        where T : IFormattable, IUtf8SpanParsable<T>, ISpanParsable<T>
    {
        var parsed = Internals.InvariantFloatingPoint.TryParse(text.AsSpan(), out T result);
        var utf8Parsed = Internals.InvariantFloatingPoint.TryParse((ReadOnlySpan<byte>)Encoding.UTF8.GetBytes(text), out T utf8Result);
        FuzzAssert.Equal(parsed, utf8Parsed, "The UTF-16 and UTF-8 fast parsers disagree on " + FuzzAssert.Format(text));
        if (parsed)
        {
            if (!T.TryParse(text, CultureInfo.InvariantCulture, out var expected))
                FuzzAssert.Fail("The BCL rejects a value the fast parser accepts: " + FuzzAssert.Format(text));

            // The round-trip format distinguishes every value, including the negative zero
            var expectedText = expected.ToString("R", CultureInfo.InvariantCulture);
            FuzzAssert.Equal(expectedText, result.ToString("R", CultureInfo.InvariantCulture), "The " + typeof(T).Name + " is not the value of the BCL for " + FuzzAssert.Format(text));
            FuzzAssert.Equal(expectedText, utf8Result.ToString("R", CultureInfo.InvariantCulture), "The UTF-8 " + typeof(T).Name + " is not the value of the BCL for " + FuzzAssert.Format(text));
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFloatingPointSeeds()
    {
        // The values of the unit tests
        string[] values =
        [
            "0", "-0", "+0", "0.0", "-0.000", "1", "-1", "+1.5", "1.50", "-123.45", "0.1", "0.3", "3.14159", "1.", ".5", "-.5", "1e3", "1E3", "1e+3",
            "1.5e-3", "1.e3", ".5e1", "1e0000", "1e22", "1e23", "1e-22", "1e-23", "9007199254740992", "9007199254740993", "16777216", "16777217", "2048",
            "2049", "65504", "65520", "100000", "0.00001", "1234567890123456789", "12345678901234567890", "0.0000000000000000001", "12345.678901234567",
            "0.52454376", "0.1234567", "0.123456789", "-0.0018553734", "12345678.12345678", "123456789.123456789", "1.234567890123456789",
            "1.2345678901234567890", "0.12345678e-5", "0.1234567\u0130", "12.12345\u0130", "0.1234567\u0663", "16777217.000000001", "16777216.999999999",
            "33554435",
            "1.7976931348623157E+308", "4.9406564584124654E-324", "1e400", "NaN", "-Infinity", "1,000", " 1", "1 ", "1e", "1e+", "e3", ".", "-", "--1",
            "1.2.3", "0x10", "",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText("floating-point-" + i.ToString(CultureInfo.InvariantCulture), values[i]);
        }

        // The bits of the values of the unit tests of the formatter: few decimals, the shortest number, and the limits of the fast path
        double[] formatted =
        [
            0.1, 0.30000000000000004, -12.3, 1e-4, 9.9e-5, 999999999.9, 1e9, 123456789012345.6, 1234.5678901234567, 0.00010000000000000002,
            0.0001220703125, 1099511627776.0, 999999999999999.875, 1e15, 4503599627370497.0, double.MaxValue, double.NaN,
            1e16, 1e17, 99999999999999984.0, 1.2345678901234568e17, 1e23, 1e-5, 1.2345e-7, 2.9802322387695312E-08, 1e-48, 1e80, 0.0, -0.0,
            BitConverter.Int64BitsToDouble(0x35F0000000000000), BitConverter.Int64BitsToDouble(0x50AFFFFFFFFFFFFF),
        ];
        for (var i = 0; i < formatted.Length; i++)
        {
            var bits = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(bits, BitConverter.DoubleToInt64Bits(formatted[i]));
            yield return ("floating-point-bits-" + i.ToString(CultureInfo.InvariantCulture), bits);
        }

        // The bits of floats in the first 4 bytes, and of a double whose low half is 0 after them: with and without an exponent, the smallest
        // normal value, and the values that are left to the BCL
        float[] singles = [0.1f, 1f / 3, -12.3f, 1e-4f, 9.9e-5f, 1e8f, 1e9f, 16777216f, float.MaxValue, 1.17549435e-38f, 1e-40f, float.NaN, -0f];
        for (var i = 0; i < singles.Length; i++)
        {
            var bits = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(bits, BitConverter.SingleToInt32Bits(singles[i]));
            yield return ("floating-point-single-bits-" + i.ToString(CultureInfo.InvariantCulture), bits);
        }
    }

    /// <summary>
    /// <c>flags, names, 0xFF, lookups</c>: bit 0 of <c>flags</c> compares the names ignoring the case; <c>names</c> are the names of the header, separated
    /// by commas; each byte of <c>lookups</c> picks a name of a column, one of another case, or a missing one, as the instance of the header, a
    /// reused instance, or a new one. Whatever the order and the instances, the header finds the first column with the name, as a linear search does.
    /// </summary>
    [FuzzTarget("csv-header")]
    [FuzzSeedSource(nameof(GetHeaderSeeds))]
    [FuzzDictionary(nameof(HeaderLookupTokens))]
    internal static void HeaderLookup(byte flags, ReadOnlySpan<byte> data)
    {
        var names = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0xFF)).Split(',');
        if (names.Length > 64)
        {
            names = names[..64];
        }

        var comparer = (flags & 1) != 0 ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var header = new CsvHeader(names, comparer);
        string[] queries = [.. names.Select(name => new string(name.AsSpan())), .. names.Select(name => name.ToUpperInvariant()), "missing"];
        foreach (var lookup in data)
        {
            var index = lookup & 0x3F;
            var query = (lookup >> 6) switch
            {
                0 => queries[index % queries.Length],
                1 => new string(queries[index % queries.Length].AsSpan()),
                _ => names[index % names.Length],
            };

            var expected = Array.FindIndex(names, name => comparer.Equals(name, query));
            FuzzAssert.Equal(expected, header.IndexOf(query), "The header does not find the first column with the name: " + query);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHeaderSeeds()
    {
        yield return ("header-in-order", [0x00, .. "Id,Name,Email,Amount"u8, 0xFF, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3]);
        yield return ("header-any-order", [0x01, .. "Id,Name,id,Email"u8, 0xFF, 3, 2, 1, 0, 0x44, 0x83, 6, 5, 4, 8, 0xC2, 2, 1]);
        yield return ("header-wide", [0x00, .. Encoding.UTF8.GetBytes(string.Join(',', Enumerable.Range(0, 20).Select(i => "c" + (i % 18).ToString(CultureInfo.InvariantCulture)))), 0xFF, 0, 1, 19, 18, 0x52, 0x93, 40, 20, 19, 0, 17]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIso8601Seeds()
    {
        string[] values = ["2020-01-01T00:00:00.0000000Z", "2026-11-21T00:00:00.0000000", "2020-03-05T12:34:56.7890000+02:00", "2024-02-29", "12:34:56", "12:34:56.1234567", "23:59:59.9999999", "0001-01-01T00:00:00.0000000-01:00", "9999-12-31T23:59:59.9999999+14:00"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText("iso8601-" + i.ToString(CultureInfo.InvariantCulture), values[i]);
        }
    }

    private static FuzzRecord CreateRecord(ReadOnlySpan<byte> data)
    {
        var flags = FuzzReader.ReadByte(ref data);
        var number = data.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(data) : flags;
        var ratio = data.Length >= 12 ? BinaryPrimitives.ReadDoubleLittleEndian(data[4..]) : flags / 4.0;
        var dayNumber = data.Length >= 16 ? (int)(BinaryPrimitives.ReadUInt32LittleEndian(data[12..]) % (uint)DateOnly.MaxValue.DayNumber) : flags * 1000;
        var text = FuzzText.Decode(data.Length > 16 ? data[16..] : data);
        return new FuzzRecord
        {
            Text = (flags & 0x01) != 0 ? null : text,
            Number = number,
            Ratio = (flags & 0x02) != 0 ? null : ratio,
            Kind = (FuzzKind)((flags >> 2) % 3),
            Date = (flags & 0x10) != 0 ? null : DateOnly.FromDayNumber(dayNumber),
            Flag = (flags & 0x20) != 0,
            Bytes = (flags & 0x40) != 0 ? null : data.ToArray(),
        };
    }

    private static string Describe(FuzzRecord record) => Describe(record, utf8: false);

    private static string Describe(FuzzRecord record, bool utf8)
    {
        // null and an empty value cannot be told apart: a string is read as an empty string, an array as an empty array
        var text = record.Text ?? "";
        if (utf8)
        {
            text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        }

        var bytes = Convert.ToBase64String(record.Bytes ?? []);
        return string.Create(CultureInfo.InvariantCulture, $"{FuzzText.Escape(text)}|{record.Number}|{record.Ratio?.ToString("R", CultureInfo.InvariantCulture) ?? "null"}|{record.Kind}|{record.Date?.ToString("O", CultureInfo.InvariantCulture) ?? "null"}|{record.Flag}|{bytes}");
    }

    // The line numbers count the line terminators of the quoted values
    private static string ReadPositions(string text, CsvReaderOptions options)
    {
        var result = new StringBuilder();
        using var reader = CsvReader.CreateFromString(text, options);
        while (reader.Read())
        {
            result.Append(CultureInfo.InvariantCulture, $"{reader.RowIndex} {reader.LineNumber} {reader.Position}\n");
        }

        return result.ToString();
    }

    private static string ReadUtf16(CsvReader reader, bool async = false)
    {
        using (reader)
        {
            var records = new List<string>();
            var previousLine = 0L;
            while (true)
            {
                // Each record consumes at least one character
                FuzzAssert.True(records.Count <= 1_000_000, "The reader returns too many records");
                if (!(async ? reader.ReadAsync().AsTask().GetAwaiter().GetResult() : reader.Read()))
                    break;

                FuzzAssert.Equal((long)records.Count, reader.RowIndex, "The row index is not the index of the record");
                FuzzAssert.True(reader.LineNumber > previousLine, "The line numbers of the records do not increase");
                previousLine = reader.LineNumber;
                var record = reader.Current;
                CheckFields(record, reader.Separator);
                records.Add(DescribeRecord(record.ToStringArray()));
            }

            return DescribeHeader(reader.Header) + string.Join("\n", records);
        }
    }

    // The raw values of a record are its text, split at the separators outside the quoted values
    private static void CheckFields(CsvRecord record, char separator)
    {
        var raw = new StringBuilder();
        for (var i = 0; i < record.ColumnCount; i++)
        {
            var field = record[i];
            FuzzAssert.Equal(i, field.ColumnIndex, "The column index of a field is not its index in the record");
            if (i > 0)
            {
                raw.Append(separator);
            }

            raw.Append(field.RawSpan);
        }

        FuzzAssert.Equal(record.RawSpan.ToString(), raw.ToString(), "The raw values of a record are not its text");
    }

    private static void CheckFields(Utf8CsvRecord record, char separator)
    {
        var raw = new List<byte>();
        for (var i = 0; i < record.ColumnCount; i++)
        {
            var field = record[i];
            FuzzAssert.Equal(i, field.ColumnIndex, "The column index of a field is not its index in the record");
            if (i > 0)
            {
                raw.Add((byte)separator);
            }

            raw.AddRange(field.RawUtf8Span);
        }

        FuzzAssert.True(record.RawUtf8Span.SequenceEqual(CollectionsMarshal.AsSpan(raw)), "The raw values of a record are not its bytes");
    }

    private static string ReadUtf8(Utf8CsvReader reader, bool async = false)
    {
        using (reader)
        {
            var records = new List<string>();
            while (async ? reader.ReadAsync().AsTask().GetAwaiter().GetResult() : reader.Read())
            {
                CheckFields(reader.Current, reader.Separator);
                records.Add(DescribeRecord(reader.Current.ToStringArray()));
            }

            return DescribeHeader(reader.Header) + string.Join("\n", records);
        }
    }

    private static string DescribeRecord(string[] values) => "[" + string.Join(", ", values.Select(FuzzText.Escape)) + "]";

    // Described once, not with each record: thousands of column names and thousands of short records fit in an input
    private static string DescribeHeader(CsvHeader? header) => header is null ? "" : "header: " + DescribeRecord([.. header.ColumnNames]) + "\n";

    private static string Describe(string[][] records) => string.Join("\n", records.Select(DescribeRecord));

    private static string RemoveUnquotable(string value, char separator, char? quote)
    {
        if (quote is not null)
            return value;

        return new string([.. value.Where(c => c != separator && c is not '\r' and not '\n')]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetReaderSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            // Comma and double quote, with and without a header, read whole or in small chunks, with and without pooling the strings; then other dialects
            var dialect = (byte)((index % 4) switch { 0 => 0x00, 1 => 0x40, 2 => 0x09, _ => 0x10 | 0x03 });
            if (index % 5 is 0)
            {
                dialect |= 0x80;
            }

            yield return FuzzSeed.FromText(name, [dialect, (byte)((index % 3 is 0 ? 0 : 0x13) | (index % 7 is 1 or 4 ? 0x80 : 0))], text);
            index++;
        }

        // Several records in each block of the vectors, with empty lines and comments between them, and enough records for several batches. Then quoted
        // values around the size of a vector, with doubled quotes.
        var shortRecords = string.Concat(Enumerable.Repeat("a,b\n,\n\n\r\n#c,d\nef\r\n,,\r#\ng,\u00E9\n", 40)) + new string('h', 70) + "\n";
        var shortQuoted = string.Concat(Enumerable.Range(0, 70).Select(length => "\"\"\"\",\"" + new string('i', length) + "\"\"" + new string('j', length % 7) + "\",\"k,l\"\n"));
        yield return FuzzSeed.FromText("records-in-block", [0x00, 0x00], shortRecords);
        yield return FuzzSeed.FromText("records-in-block-comments", [0x80, 0x10], shortRecords);
        yield return FuzzSeed.FromText("records-in-block-comments-header-chunks", [0xC0, 0x13], shortRecords);
        yield return FuzzSeed.FromText("quoted-values-in-vector", [0x00, 0x10], shortQuoted);
        yield return FuzzSeed.FromText("quoted-values-in-vector-chunks", [0x00, 0x13], shortQuoted);

        // Pooled strings: repeated values, values that differ by one character, and values around the longest pooled length (32 characters)
        var pooled = string.Concat(Enumerable.Repeat("a,b,ab,ba,\"a\",,é,😀\nab,ba,b,a,aa,\"\",😀,é\r\n", 3))
            + new string('x', 32) + "," + new string('x', 31) + "y," + new string('x', 33) + "\n" + new string('x', 31) + "y," + new string('x', 32) + ",\"" + new string('x', 32) + "\"\n";
        yield return FuzzSeed.FromText("pooled-strings", [0x00, 0x80], pooled);
        yield return FuzzSeed.FromText("pooled-strings-header-chunks", [0x40, 0x93], pooled);
        yield return FuzzSeed.FromText("pooled-strings-chunks", [0x00, 0xA5], pooled);

        // Strings pooled up to 1024 characters, the maximum: paths, and values around 1024 characters and 1024 UTF-8 bytes. Then up to 6 characters.
        var path = "/usr/share/dotnet/sdk/11.0.100/Sdks/Microsoft.NET.Sdk/targets/";
        var longPooled = string.Concat(Enumerable.Repeat(path + "a.targets," + path + "b.props,\"" + path + "\"\n", 3))
            + new string('x', 1024) + "," + new string('x', 1025) + "," + new string('é', 512) + "," + new string('é', 513) + "\n"
            + new string('x', 1024) + "," + new string('é', 512) + "\n";
        yield return FuzzSeed.FromText("pooled-strings-long", [0x00, 0xC0], longPooled);
        yield return FuzzSeed.FromText("pooled-strings-long-chunks", [0x40, 0xD2], longPooled);
        yield return FuzzSeed.FromText("pooled-strings-short", [0x00, 0xCB], pooled);

        // Only the first byte order mark is skipped
        yield return FuzzSeed.FromText("byte-order-marks", [0x00, 0x00], "\uFEFF\uFEFFa,b\nc,d");
        yield return FuzzSeed.FromText("byte-order-marks-header-chunks", [0x40, 0x13], "\uFEFF\uFEFF\uFEFFa,b\nc,d");
        yield return FuzzSeed.FromText("byte-order-marks-only", [0x00, 0x10], "\uFEFF\uFEFF");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetValueKernelsSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            yield return FuzzSeed.FromText("kernels-" + name, [(byte)((index % 5 is 0 ? 0x40 : 0) | (index % 2 is 0 ? 0x20 : index % 32))], text);
            index++;
        }

        yield return FuzzSeed.FromText("kernels-quotes", [0x20], new string('"', 100));
        yield return FuzzSeed.FromText("kernels-odd-quotes", [0x07], new string('"', 65) + "a\"\"b");
        yield return FuzzSeed.FromText("kernels-long", [0x20], new string('b', 5000) + "\"\"" + new string('c', 300));
        yield return FuzzSeed.FromText("kernels-long-plain", [0x20], new string('b', 4500));
        yield return FuzzSeed.FromText("kernels-long-plain-overlap", [0x20], new string('b', 257));
        yield return FuzzSeed.FromText("kernels-long-separator-at-end", [0x20], new string('b', 600) + ",");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetReaderBadDataSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            // Comma and double quote, with and without a header, with the column count checked, with the values trimmed, then other dialects
            var dialect = (byte)((index % 4) switch { 0 => 0x00, 1 => 0x40, 2 => 0x09, _ => 0x10 | 0x03 });
            var chunks = (byte)((index % 3 is 0 ? 0 : 0x13) | (index % 5 is 1 ? 0x40 : 0) | (index % 7 is 2 ? 0x80 : 0));
            yield return FuzzSeed.FromText("bad-data-" + name, [dialect, chunks], text);
            index++;
        }

        // Trimmed values: spaces around the quotes, in runs longer than a block, and characters after a closing quote and its spaces
        var spaces = new string(' ', 70);
        var trimmed = " \"a\" , \"b,c\" ,d\n  \"x\"\"y\"  ,  \" z \"  ,\"\"\n" + spaces + "\"a\"" + spaces + ",b\n\"c\"" + spaces + spaces + "\n";
        var trimmedErrors = "\"a\" b,c\na \"b,c\",d\n\"a\" \"b\"\n \"a\nb\" ,c\n\"a\"" + spaces + "b\n";
        yield return FuzzSeed.FromText("bad-data-trimmed", [0x00, 0x80], trimmed);
        yield return FuzzSeed.FromText("bad-data-trimmed-chunks", [0x40, 0xD3], trimmed);
        yield return FuzzSeed.FromText("bad-data-trimmed-errors", [0x00, 0x80], trimmedErrors);
        yield return FuzzSeed.FromText("bad-data-trimmed-errors-chunks", [0x00, 0x93], trimmed + trimmedErrors + trimmed);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRoundTripSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            var data = new List<byte> { (byte)((index % 8) | ((index % 4) << 5) | (index % 5 is 0 ? 0x80 : 0)), (byte)((index % 2) | (index % 3 is 0 ? 0 : 0x26) | (index % 7 is 0 ? 0x80 : 0)) };
            AddRows(data, text);
            yield return (name, data.ToArray());
            index++;
        }

        yield return ("special-values", [0x00, 0x00, .. "a,b"u8, 0xFE, .. "\"q\""u8, 0xFE, .. "line\r\nbreak"u8, 0xFE, 0xFE, 0xFD, 0xFF, 0xFD, 0xFF, 0xFF, .. "x"u8]);
        yield return ("header", [0x00, 0x01, .. "A"u8, 0xFE, .. "B"u8, 0xFE, .. "A"u8, 0xFF, .. "1"u8, 0xFE, .. "2"u8, 0xFF, .. "3"u8]);
        yield return ("no-quote", [0x10 | 0x80, 0x22, .. "a,b"u8, 0xFE, .. "c\nd"u8, 0xFF, .. "e\"f"u8]);
        yield return ("utf8-always", [0x80, 0x80, .. "é"u8, 0xFE, .. "😀"u8, 0xFF, 0xFD]);
        yield return ("surrogates", [0x07 | 0x18 | 0x40, 0x03, .. FuzzText.Encode("\uD800x\uDC00"), 0xFE, .. FuzzText.Encode("\uDC00\uDC00"), 0xFF, .. FuzzText.Encode("😀")]);
        yield return ("formulas", [0x00, 0x40, .. "=1+1"u8, 0xFE, .. "+a"u8, 0xFE, .. "-"u8, 0xFE, .. "@x,y"u8, 0xFE, .. "\t\"q\""u8, 0xFF, .. "\rz"u8, 0xFE, .. "'=x"u8]);
        yield return ("formulas-apostrophe-quote", [0x08, 0x40, .. "=1"u8, 0xFE, .. "+a'b"u8, 0xFE, .. "plain"u8, 0xFE, .. "@x"u8, 0xFE, .. "-"u8, 0xFE, .. "="u8]);
        yield return ("formulas-apostrophe-quote-utf8-always", [0x08 | 0x80, 0x40 | 0x80, .. "=1"u8, 0xFE, .. "a"u8, 0xFF, .. "-'"u8]);
        yield return ("formulas-full-width", [0x81, 0x40, .. "＝1"u8, 0xFE, .. "＋a,b"u8, 0xFE, .. "＠"u8, 0xFE, .. "－"u8, 0xFE, .. "（"u8, 0xFF, .. "\nz"u8]);
        yield return ("byte-order-mark", [0x80, 0x00, 0xEF, 0xBB, 0xBF, .. "a"u8, 0xFE, 0xEF, 0xBB, 0xBF, 0xFF, 0xEF, 0xBB, 0xBF]);
        yield return ("outer-spaces", [0x00, 0x20, .. " a"u8, 0xFE, .. "b "u8, 0xFE, .. " "u8, 0xFE, .. "c d"u8, 0xFF, .. " \"q\" "u8]);
        yield return ("outer-spaces-formulas-utf8", [0x88, 0x61, .. " a"u8, 0xFE, .. "= "u8, 0xFF, .. "é "u8, 0xFE, .. " ' "u8]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWriterSeeds()
    {
        var index = 0;
        foreach (var (name, text) in GetTexts())
        {
            var data = new List<byte> { (byte)((index % 8) | ((index % 4) << 5) | (index % 5 is 0 ? 0x80 : 0)), (byte)((index % 4) | (index % 3 is 0 ? 0x04 : 0) | ((index % 6) << 3)) };
            AddRows(data, text);
            yield return ("writer-" + name, data.ToArray());
            index++;
        }

        yield return ("formulas", [0x00, 0x04, .. "=1+1"u8, 0xFE, .. "+a"u8, 0xFE, .. "-"u8, 0xFE, .. "@x,y"u8, 0xFE, .. "\t\"q\""u8, 0xFF, .. "\rz"u8]);
        yield return ("always-small-buffer", [0x80, 0x01 | 0x04, .. "a\"b"u8, 0xFE, 0xFD, 0xFE, 0xFE, .. "é😀"u8, 0xFF, 0xFD]);
        yield return ("never", [0x01, 0x02 | 0x08, .. "a;b"u8, 0xFE, .. "c\nd"u8]);
        yield return ("formulas-other-separators", [0x02 | 0x80, 0x04, .. "a,=1"u8, 0xFE, .. "b;c"u8, 0xFE, .. "＝1"u8, 0xFE, .. "\n"u8]);
        yield return ("byte-order-mark", [0x00, 0x08, 0xEF, 0xBB, 0xBF, .. "a"u8, 0xFE, 0xEF, 0xBB, 0xBF, 0xFF, 0xEF, 0xBB, 0xBF]);
        yield return ("outer-spaces", [0x80, 0x80, .. " a"u8, 0xFE, .. "é "u8, 0xFE, .. " "u8, 0xFE, .. "b c"u8]);
        yield return ("outer-spaces-never", [0x00, 0x82, .. " a"u8, 0xFE, .. "b "u8]);
    }

    // The texts of the tests split into rows on their line terminators and into values on commas
    private static void AddRows(List<byte> data, string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                data.Add(0xFF);
            }

            var values = lines[i].Split(',');
            for (var j = 0; j < values.Length; j++)
            {
                if (j > 0)
                {
                    data.Add(0xFE);
                }

                data.AddRange(FuzzText.Encode(values[j]));
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSerializerRoundTripSeeds()
    {
        yield return ("empty", Array.Empty<byte>());
        yield return ("one", [0x00, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF8, 0x3F, 10, 0, 0, 0, .. "text, with \"quotes\""u8]);
        yield return ("nulls", [0x01 | 0x02 | 0x10 | 0x40, 0xFF, 0x24, .. "a\r\nb"u8]);
        yield return ("several", [0x04, .. "x"u8, 0xFF, 0x08, .. "y"u8, 0xFF, 0x20, .. "😀é"u8]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDeserializeSeeds()
    {
        yield return FuzzSeed.FromText("valid", [], "Text,Number,Ratio,Kind,Date,Flag,bytes\r\nabc,1,1.5,First,2026-11-21,true,AQID\r\n,0,,None,,false,\r\n");
        yield return FuzzSeed.FromText("invalid-number", [], "Text,Number\nabc,x");
        yield return FuzzSeed.FromText("pooled-strings", [], "Text,Number\nabc,1\nabc,2\n\"abc\",3\nabcdefghij,4\nabcdefghij,5\né,6\n,7\né,8\n\"a\"\"b\",9\n\"a\"\"b\",10");
        yield return FuzzSeed.FromText("reordered", [], "Flag,Text,Unknown\n1,\"a,b\",z\n0,c,");
        foreach (var (name, text) in GetTexts())
        {
            yield return FuzzSeed.FromText("deserialize-" + name, [], text);
        }
    }

    private static IEnumerable<(string Name, string Text)> GetTexts()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in (string[])["CsvReaderTests.cs", "CsvWriterTests.cs", "CsvSerializerTests.cs"])
        {
            var source = FuzzResources.ReadText(typeof(CsvFuzzTargets).Assembly, file);
            var index = 0;
            foreach (Match match in StringLiteralRegex().Matches(source))
            {
                var text = Regex.Unescape(match.Groups["value"].Value);
                if (text.Length > 0 && seen.Add(text))
                {
                    yield return (string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileNameWithoutExtension(file)}-{index++}"), text);
                }
            }
        }

        // The inputs of the public test suites the unit tests run
        foreach (var (suite, property) in ((string, string)[])[("csv-spectrum", "csv"), ("papaparse", "input")])
        {
            using var document = JsonDocument.Parse(FuzzResources.ReadText(typeof(CsvFuzzTargets).Assembly, suite + ".cases.json"));
            var index = 0;
            foreach (var testCase in document.RootElement.EnumerateArray())
            {
                var text = testCase.GetProperty(property).GetString()!;
                if (text.Length > 0 && seen.Add(text))
                {
                    yield return (string.Create(CultureInfo.InvariantCulture, $"{suite}-{index++}"), text);
                }
            }
        }

        yield return ("quoted", "a,\"b,c\",\"d\"\"e\"\r\n\"multi\nline\",,\"\"\n\"unterminated");
        yield return ("blank-lines", "\n\r\n\r\ra\n");
        yield return ("quote-in-value", "a\"b,\"c\"d\"\"e");
        yield return ("comments", "# c,\"x\na,b\n#\n\n\"#q\",1\r\n# end,\r\nz");
        yield return ("bom", "\uFEFFa,b\n1,2");
        yield return ("long", new string('a', 100) + "," + new string('b', 70) + "\n\"" + new string('q', 50) + "\"\"\"");

        // Records longer than the SIMD blocks, whose quotes, escaped quotes and line terminators fall anywhere in them, then records the SIMD scan
        // leaves to the general scan, and regular records again
        yield return ("long-records", string.Concat(Enumerable.Range(0, 12).Select(i => "\"" + new string('a', i * 7) + "\"\"x\"," + new string('b', 61 - i) + ",\"c,d\"" + (i % 3 is 0 ? "\r\n" : "\n"))) + "\"e\"f,g\nh,\"i\nj\"\n\"k\",l\r\n" + string.Concat(Enumerable.Repeat("m,\"n\"\"o\",p\n", 10)));

        // ASCII records, whose values become strings without validation, around records with other characters in the same blocks
        yield return ("ascii-records", string.Concat(Enumerable.Range(0, 16).Select(i => new string('a', i * 5) + "," + (i % 4 is 1 ? "é" : i % 4 is 2 ? "😀" : "b") + ",\"c\"\"d\"\n")));
    }

    [GeneratedRegex("""(?<![@$"\\])"(?<value>(?:[^"\\\r\n]|\\.)*)"(?!")""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();

    private sealed record BadData(CsvBadDataKind Kind, long? RowIndex, long LineNumber, long Position, int? ColumnIndex, string? ColumnName, string Message, string Exception)
    {
        public static BadData Create(CsvBadDataContext context) => new(context.Kind, context.RowIndex, context.LineNumber, context.Position, context.ColumnIndex, context.ColumnName, context.Message, context.Exception.Message);
    }

    private sealed class DeserializeErrorState(CsvDeserializationErrorAction action)
    {
        public CsvDeserializationErrorAction Action { get; } = action;

        public List<DeserializeError> Errors { get; } = [];
    }

    private sealed record DeserializeError(CsvDeserializationErrorKind Kind, long? RowIndex, long? LineNumber, int? ColumnIndex, string? MemberName, string? RawValue);
}
