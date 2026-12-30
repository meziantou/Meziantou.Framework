using System.Buffers;
using System.Text;

namespace Meziantou.Framework.Csv.Tests;

public class CsvWriterTests
{
    [Fact]
    public void Write()
    {
        #region CsvWriter_Write
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { NewLine = "\n" }))
        {
            writer.WriteRow("Name", "Age", "City");
            writer.WriteRow("Alice", "30", "New York");

            // Write a row value by value: numbers are formatted in the buffer, with the invariant culture
            writer.WriteField("Bob");
            writer.WriteField(25);
            writer.WriteField("London, UK"); // Quoted: the value contains the separator
            writer.EndRow();
        } // Disposing the writer flushes the data

        Assert.Equal("Name,Age,City\nAlice,30,New York\nBob,25,\"London, UK\"\n", output.ToString());
        #endregion
    }

    [Fact]
    public void Utf8Write()
    {
        #region Utf8CsvWriter_Write
        using var stream = new MemoryStream();
        using (var writer = Utf8CsvWriter.Create(stream, leaveOpen: true))
        {
            writer.WriteRow("Product", "Price");
            writer.WriteField("Café"u8); // UTF-8 bytes are written as they are
            writer.WriteField(3.5m, "F2");
            writer.EndRow();
        }

        Assert.Equal("Product,Price\r\nCafé,3.50\r\n", Encoding.UTF8.GetString(stream.ToArray()));
        #endregion
    }

    [Fact]
    public async Task WriteFile()
    {
        try
        {
            #region CsvWriter_WriteFile
            await using (var writer = CsvWriter.CreateToFile("export.csv"))
            {
                writer.WriteRow("Name", "Age");
                await writer.WriteRowAsync(["Alice", "30"]);
            } // Disposing the writer flushes the data and closes the file

            var content = await File.ReadAllTextAsync("export.csv");
            Assert.Equal("Name,Age\r\nAlice,30\r\n", content);
            #endregion
        }
        finally
        {
            File.Delete("export.csv");
        }
    }

    [Fact]
    public void Quoting()
    {
        #region CsvWriter_Quoting
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { NewLine = "\n" }))
        {
            writer.WriteRow("comma, here", "quote \" here", "line\nbreak", "plain");
        }

        Assert.Equal("\"comma, here\",\"quote \"\" here\",\"line\nbreak\",plain\n", output.ToString());
        #endregion
    }

    [Fact]
    public void QuoteModes()
    {
        #region CsvWriter_QuoteModes
        var always = new StringBuilder();
        using (var writer = CsvWriter.Create(always, new CsvWriterOptions { QuoteMode = CsvQuoteMode.Always, NewLine = "\n" }))
        {
            writer.WriteRow("a", "b");
        }

        var never = new StringBuilder();
        using (var writer = CsvWriter.Create(never, new CsvWriterOptions { QuoteMode = CsvQuoteMode.Never, NewLine = "\n" }))
        {
            writer.WriteRow("a,b", "c");
        }

        Assert.Equal("\"a\",\"b\"\n", always.ToString());
        Assert.Equal("a,b,c\n", never.ToString()); // Never: the value is written as it is
        #endregion
    }

    [Fact]
    public void EscapeFormulas()
    {
        #region CsvWriter_EscapeFormulas
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { EscapeFormulas = true, NewLine = "\n" }))
        {
            writer.WriteField("=HYPERLINK(\"http://example.com\")");
            writer.WriteField(-5); // Numbers are not escaped
            writer.EndRow();
        }

        Assert.Equal("\"'=HYPERLINK(\"\"http://example.com\"\")\",-5\n", output.ToString());
        #endregion
    }

    [Fact]
    public void EscapeFormulas_SingleQuote()
    {
        #region CsvWriter_EscapeFormulasSingleQuote
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { EscapeFormulas = true, Quote = '\'', NewLine = "\n" }))
        {
            writer.WriteRow("=1", "+a'b", "plain");
        }

        // The escaped values are quoted and their prefix is doubled, so they read back with the prefix
        Assert.Equal("'''=1','''+a''b',plain\n", output.ToString());
        #endregion
    }

    [Fact]
    public void EscapeFormulas_SameAsReference()
    {
        // Only the first character makes a value a formula: the other values take the paths of the plain text
        string[] values = ["", .. new[] { "=", "+", "-", "@", "\t", "\r", "\n", "'", "a", "é", "Ľ", "\u013D", "\u2212", "😀", "\uFF1D", "\uFF0B", "\uFF0D", "\uFF20", "\uFF1E", "\uFF21" }.SelectMany(prefix => new[] { "", "b", "=b", "b,c", "b;c", "b\tc", "b\"c", "b'c", "é", new string('b', 40) }.Select(suffix => prefix + suffix))];
        foreach (var quoteMode in (CsvQuoteMode[])[CsvQuoteMode.AsNeeded, CsvQuoteMode.Always])
        {
            foreach (var quote in (char?[])['"', '\'', '='])
            {
                foreach (var newLine in (string[])["\n", "\r\n", "|\n"])
                {
                    var options = new CsvWriterOptions { EscapeFormulas = true, QuoteMode = quoteMode, Quote = quote, NewLine = newLine };
                    foreach (var value in values)
                    {
                        string[] row = [value, value];
                        var expected = Reference(row, options);

                        var output = new StringBuilder();
                        using (var writer = CsvWriter.Create(output, options))
                        {
                            writer.WriteRow(row);
                        }

                        Assert.Equal(expected, output.ToString());

                        var buffer = new ArrayBufferWriter<byte>();
                        using (var writer = Utf8CsvWriter.Create(buffer, options))
                        {
                            writer.WriteRow(row);
                        }

                        Assert.Equal(expected, Encoding.UTF8.GetString(buffer.WrittenSpan));

                        buffer.ResetWrittenCount();
                        using (var writer = Utf8CsvWriter.Create(buffer, options))
                        {
                            writer.WriteField(Encoding.UTF8.GetBytes(value));
                            writer.WriteField(Encoding.UTF8.GetBytes(value));
                            writer.EndRow();
                        }

                        Assert.Equal(expected, Encoding.UTF8.GetString(buffer.WrittenSpan));
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(CsvQuoteMode.AsNeeded, false)]
    [InlineData(CsvQuoteMode.AsNeeded, true)]
    [InlineData(CsvQuoteMode.Always, false)]
    [InlineData(CsvQuoteMode.Always, true)]
    public void EscapeFormulas_SingleQuote_RoundTrip(CsvQuoteMode quoteMode, bool utf8)
    {
        string?[] values = ["=1", "+a'b", "-", "@x", "\tt", "\rr", "plain", "'", "=", ""];
        var options = new CsvWriterOptions { EscapeFormulas = true, Quote = '\'', QuoteMode = quoteMode, NewLine = "\n" };
        string text;
        if (utf8)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = Utf8CsvWriter.Create(buffer, options))
            {
                writer.WriteRow(values);
            }

            text = Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        else
        {
            var builder = new StringBuilder();
            using (var writer = CsvWriter.Create(builder, options))
            {
                writer.WriteRow(values);
            }

            text = builder.ToString();
        }

        using var reader = CsvReader.CreateFromString(text, new CsvReaderOptions { Quote = '\'', HasHeaderRow = false });
        Assert.True(reader.Read());
        Assert.Equal(["'=1", "'+a'b", "'-", "'@x", "'\tt", "'\rr", "plain", "'", "'=", ""], reader.Current.ToStringArray());
        Assert.False(reader.Read());
    }

    [Fact]
    public void CustomSeparator()
    {
        #region CsvWriter_CustomSeparator
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { Separator = ';', NewLine = "\n" }))
        {
            writer.WriteRow("Column1", "Column2");
            writer.WriteField(1.5); // The invariant culture writes a dot, not the separator
            writer.WriteField("a;b");
            writer.EndRow();
        }

        Assert.Equal("Column1;Column2\n1.5;\"a;b\"\n", output.ToString());
        #endregion
    }

    [Fact]
    public async Task WriteAsync()
    {
        #region CsvWriter_WriteAsync
        using var stream = new MemoryStream();
        await using (var writer = Utf8CsvWriter.Create(stream, leaveOpen: true))
        {
            for (var i = 0; i < 1000; i++)
            {
                writer.WriteField(i);
                writer.WriteField("value");
                await writer.EndRowAsync(); // Sends the buffer to the stream asynchronously when it is mostly full
            }
        }

        Assert.HasCount(1000, Encoding.UTF8.GetString(stream.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        #endregion
    }

    [Fact]
    public void WriteField_MatchesReference()
    {
        // Every option that changes how a value is escaped, with values that need quotes, escaped quotes or an escaped formula, of lengths around the
        // vector sizes, values that are not ASCII, and small buffers that grow while a value is written
        string[] values = ["", "a", "plain", "a,b", "a\"b", "\"", "\"\"", "line\nbreak", "cr\r", "=1+1", "+1", "-1", "@a", "\tx", "\rx", "x;y", "a|b", new string('a', 15), new string('a', 16) + ",", new string('"', 33), new string('b', 70) + "\"" + new string('c', 70), "é", "é,ü", "日\"本😀"];
        CsvWriterOptions[] options =
        [
            new() { NewLine = "\n" },
            new() { NewLine = "\r\n", BufferSize = 1 },
            new() { QuoteMode = CsvQuoteMode.Always, BufferSize = 7 },
            new() { QuoteMode = CsvQuoteMode.Never },
            new() { Quote = null },
            new() { EscapeFormulas = true, BufferSize = 3 },
            new() { EscapeFormulas = true, QuoteMode = CsvQuoteMode.Always },
            new() { Separator = ';', Quote = '\'', NewLine = "|\n" },
            new() { Quote = '\'', EscapeFormulas = true, BufferSize = 1 },
            new() { Quote = '\'', EscapeFormulas = true, QuoteMode = CsvQuoteMode.Always },
        ];

        foreach (var option in options)
        {
            foreach (var first in values)
            {
                foreach (var second in (string?[])[null, .. values])
                {
                    string[] row = second is null ? [first] : [first, second];
                    var output = new StringBuilder();
                    using (var writer = CsvWriter.Create(output, option))
                    {
                        writer.WriteRow(row);
                    }

                    var buffer = new ArrayBufferWriter<byte>();
                    using (var writer = Utf8CsvWriter.Create(buffer, option))
                    {
                        writer.WriteRow(row);
                    }

                    var expected = Reference(row, option);
                    Assert.Equal(expected, output.ToString());
                    Assert.Equal(expected, Encoding.UTF8.GetString(buffer.WrittenSpan));
                }
            }
        }
    }

    [Fact]
    public void WriteField_SpecialCharacterAtEveryPosition()
    {
        // The plain values are checked while they are copied, by blocks of 8 or 16 elements and an overlapping last block: a special character at
        // every position of values of every length around the block sizes. U+012C and U+0A0D narrow to the bytes of ',' and CR, which must not match.
        char[] specials = [',', '"', '\r', '\n', ';', '\'', 'é', 'Ĭ', '਍'];
        CsvWriterOptions[] options = [new() { NewLine = "\n" }, new() { Separator = ';', Quote = '\'' }, new() { NewLine = "\n", EscapeFormulas = true }];
        foreach (var option in options)
        {
            for (var length = 0; length <= 48; length++)
            {
                var plain = new string('a', length);
                string[] values = [plain, .. specials.SelectMany(special => Enumerable.Range(0, length).Select(position => string.Concat(plain.AsSpan(0, position), [special], plain.AsSpan(position + 1))))];
                foreach (var value in values)
                {
                    string[] row = [value, value];
                    var expected = Reference(row, option);

                    var output = new StringBuilder();
                    using (var writer = CsvWriter.Create(output, option))
                    {
                        writer.WriteRow(row);
                    }

                    Assert.Equal(expected, output.ToString());

                    var buffer = new ArrayBufferWriter<byte>();
                    using (var writer = Utf8CsvWriter.Create(buffer, option))
                    {
                        writer.WriteRow(row);
                        foreach (var field in row)
                        {
                            writer.WriteField(Encoding.UTF8.GetBytes(field));
                        }

                        writer.EndRow();
                    }

                    Assert.Equal(expected + expected, Encoding.UTF8.GetString(buffer.WrittenSpan));
                }
            }
        }
    }

    [Fact]
    public void WriteField_QuotesAtEveryPosition()
    {
        // Quotes at every position of values of every length, apostrophes that are the quote of some options, consecutive quotes, and long values
        CsvWriterOptions[] options = [new() { NewLine = "\n" }, new() { NewLine = "\n", QuoteMode = CsvQuoteMode.Always }, new() { Quote = '\'', EscapeFormulas = true }];
        var values = new List<string>();
        for (var length = 1; length <= 150; length++)
        {
            for (var position = 0; position < length; position += 1 + (length / 40))
            {
                var chars = Enumerable.Range(0, length).Select(i => (char)('a' + (i % 26))).ToArray();
                chars[position] = '"';
                chars[(position * 7) % length] = '\'';
                chars[length - 1 - (position / 2)] = '"';
                values.Add("=" + new string(chars) + ",");
            }
        }

        values.Add(string.Concat(Enumerable.Repeat("x\"'y,", 500)));
        values.Add(new string('"', 2000));
        foreach (var option in options)
        {
            foreach (var value in values)
            {
                string[] row = [value, "a"];
                var expected = Reference(row, option);

                var output = new StringBuilder();
                using (var writer = CsvWriter.Create(output, option))
                {
                    writer.WriteRow(row);
                }

                Assert.Equal(expected, output.ToString());

                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = Utf8CsvWriter.Create(buffer, option))
                {
                    writer.WriteRow(row);
                    writer.WriteField(Encoding.UTF8.GetBytes(value));
                    writer.EndRow();
                }

                Assert.Equal(expected + Reference([value], option), Encoding.UTF8.GetString(buffer.WrittenSpan));
            }
        }
    }

    [Fact]
    public void WriteField_SpecialCharactersOfNumbers()
    {
        // Numbers and dates written with the invariant culture are not searched for characters that need quotes, unless one of their characters is
        // special or every value is quoted
        var negativeTilde = new NumberFormatInfo { NegativeSign = "~" };
        List<(Action<CsvWriter> Write, Action<Utf8CsvWriter> WriteUtf8, Func<IFormatProvider, string> GetText)> values = [];
        Add(-12, "");
        Add(-1234567890123L, "");
        Add(UInt128.MaxValue, "");
        Add(-1.5m, "");
        Add(12.345m, "");
        Add(-12, "D5");
        Add(new DateTime(2021, 3, 4, 5, 6, 7, 890, DateTimeKind.Utc), "O");
        Add(new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Unspecified), "o");
        Add(new DateTimeOffset(2021, 3, 4, 5, 6, 7, TimeSpan.FromHours(-2)), "O");
        Add(new DateOnly(2021, 3, 4), "O");
        Add(new TimeOnly(5, 6, 7), "O");
        Add(TimeSpan.FromHours(-25.5), "c");
        Add(new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc), "yyyy,MM");
        Add(1.5, "");

        List<CsvWriterOptions> options = [new(), new() { QuoteMode = CsvQuoteMode.Always }, new() { QuoteMode = CsvQuoteMode.Never }, new() { Quote = null }, new() { FormatProvider = negativeTilde, Separator = '~' }];
        foreach (var c in "0123456789+-.:TZ")
        {
            options.Add(new() { Separator = c });
            options.Add(new() { Quote = c });
            options.Add(new() { NewLine = c + "\n" });
        }

        foreach (var option in options)
        {
            foreach (var (write, writeUtf8, getText) in values)
            {
                var output = new StringBuilder();
                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = CsvWriter.Create(output, option))
                using (var utf8Writer = Utf8CsvWriter.Create(buffer, option))
                {
                    writer.WriteField("a");
                    write(writer);
                    writer.EndRow();
                    utf8Writer.WriteField("a");
                    writeUtf8(utf8Writer);
                    utf8Writer.EndRow();
                }

                var expected = Reference(["a", getText(option.FormatProvider ?? CultureInfo.InvariantCulture)], option);
                Assert.Equal(expected, output.ToString());
                Assert.Equal(expected, Encoding.UTF8.GetString(buffer.WrittenSpan));
            }
        }

        void Add<T>(T value, string format)
            where T : ISpanFormattable, IUtf8SpanFormattable
        {
            values.Add((writer => writer.WriteField(value, format), writer => writer.WriteField(value, format), provider => value.ToString(format, provider)));
        }
    }

    [Fact]
    public void WriteField_Decimal()
    {
        // Decimals have a faster path in the default format of the invariant culture: the text is the text of the BCL
        decimal[] values = [0m, 1m, -1m, 0.5m, -0.05m, 1.50m, 0.00m, 123456789.123456789m, ulong.MaxValue, -(decimal)ulong.MaxValue, decimal.MaxValue, decimal.MinValue, new(0, 0, 0, isNegative: true, scale: 3), new(1, 0, 0, isNegative: false, scale: 28), 12.34m];
        var commaDecimal = new NumberFormatInfo { NumberDecimalSeparator = "," };
        foreach (var value in values)
        {
            var output = new StringBuilder();
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = CsvWriter.Create(output, new CsvWriterOptions { NewLine = "\n", BufferSize = 1 }))
            using (var utf8Writer = Utf8CsvWriter.Create(buffer, new CsvWriterOptions { NewLine = "\n", BufferSize = 1 }))
            {
                writer.WriteField(value);
                writer.WriteField(value, "F2");
                writer.WriteField(value, formatProvider: commaDecimal);
                writer.EndRow();
                utf8Writer.WriteField(value);
                utf8Writer.WriteField(value, "F2");
                utf8Writer.WriteField(value, formatProvider: commaDecimal);
                utf8Writer.EndRow();
            }

            var invariant = value.ToString(CultureInfo.InvariantCulture);
            var expected = invariant + "," + value.ToString("F2", CultureInfo.InvariantCulture) + "," + (invariant.Contains('.', StringComparison.Ordinal) ? "\"" + value.ToString(commaDecimal) + "\"" : value.ToString(commaDecimal)) + "\n";
            Assert.Equal(expected, output.ToString());
            Assert.Equal(expected, Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
    }

    // Quotes a value that contains the separator, the quote, a line terminator or a character of the new line, or every value with Always; doubles
    // the quotes; prefixes an escaped formula with an apostrophe, which is a quote to double when the quote character is the apostrophe
    private static string Reference(string[] row, CsvWriterOptions options)
    {
        var canQuote = options.Quote.HasValue && options.QuoteMode is not CsvQuoteMode.Never;
        var quote = options.Quote.GetValueOrDefault();
        var result = new StringBuilder();
        for (var i = 0; i < row.Length; i++)
        {
            var value = row[i];
            if (i > 0)
            {
                result.Append(options.Separator);
            }

            var formula = options.EscapeFormulas && value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '\uFF1D' or '\uFF0B' or '\uFF0D' or '\uFF20';
            var content = (formula ? "'" : "") + value;
            var needsQuotes = canQuote && (options.QuoteMode is CsvQuoteMode.Always || (i == 0 && content.Length > 0 && content[0] == options.CommentCharacter) || (formula && (quote is '\'' || options.Separator is '\'' || options.NewLine.Contains('\'', StringComparison.Ordinal))) || value.Contains(options.Separator, StringComparison.Ordinal) || value.Contains(quote, StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal) || value.AsSpan().ContainsAny(options.NewLine) || (options.EscapeFormulas && value.AsSpan().ContainsAny(",;\t")) || (options.QuoteOuterSpaces && (value is [' ', ..] or [.., ' '])));
            result.Append(needsQuotes ? quote + content.Replace(quote.ToString(), new string(quote, 2), StringComparison.Ordinal) + quote : content);
        }

        // A row with a single empty value is quoted, so that it is not read as an empty line
        if (row is [""] && canQuote && options.QuoteMode is not CsvQuoteMode.Always)
        {
            result.Append(quote, 2);
        }

        return result.Append(options.NewLine).ToString();
    }

    [Fact]
    public void SingleEmptyValue()
    {
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { NewLine = "\n" }))
        {
            writer.WriteRow("");
            writer.WriteRow((string?)null);
            writer.WriteRow("", "");
        }

        Assert.Equal("\"\"\n\"\"\n,\n", output.ToString());
    }

    [Fact]
    public void NoQuoteCharacter()
    {
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { Quote = null, NewLine = "\n" }))
        {
            writer.WriteRow("A\"", "B");
        }

        Assert.Equal("A\",B\n", output.ToString());
    }

    [Fact]
    public void NewLineCharactersAreQuoted()
    {
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { NewLine = "|\n" }))
        {
            writer.WriteRow("a|b", "c");
        }

        Assert.Equal("\"a|b\",c|\n", output.ToString());
    }

    [Fact]
    public void LargeValues()
    {
        var value = new string('a', 100_000) + "\"" + new string('b', 100_000);
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { BufferSize = 16 }))
        {
            writer.WriteRow(value, "x");
        }

        using var reader = CsvReader.CreateFromString(output.ToString(), new CsvReaderOptions { HasHeaderRow = false });
        Assert.True(reader.Read());
        Assert.Equal(value, reader.Current[0].ToString());
        Assert.Equal("x", reader.Current[1].ToString());
    }

    [Fact]
    public void Utf8_NonAscii()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = Utf8CsvWriter.Create(buffer, new CsvWriterOptions { NewLine = "\n" }))
        {
            writer.WriteRow("é,ü", "😀", "\uD800");
        }

        Assert.Equal("\"é,ü\",😀,\uFFFD\n", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void Utf8_NonAsciiNewLine()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = Utf8CsvWriter.Create(buffer, new CsvWriterOptions { NewLine = "§" }))
        {
            writer.WriteRow("a§b", "c", "é");
        }

        Assert.Equal("\"a§b\",c,\"é\"§", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void BufferWriter()
    {
        var buffer = new ArrayBufferWriter<char>();
        using (var writer = CsvWriter.Create(buffer))
        {
            writer.WriteRow("a", "b");
        }

        Assert.Equal("a,b\r\n", buffer.WrittenSpan.ToString());
    }

    [Fact]
    public void Stream_Encoding()
    {
        using var stream = new MemoryStream();
        using (var writer = CsvWriter.Create(stream, Encoding.Unicode, leaveOpen: true))
        {
            writer.WriteRow("é");
        }

        Assert.Equal("\uFEFFé\r\n", Encoding.Unicode.GetString(stream.ToArray()));
    }

    [Fact]
    public void FormatProvider()
    {
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { FormatProvider = new NumberFormatInfo { NumberDecimalSeparator = "," },NewLine = "\n" }))
        {
            writer.WriteField(1.5);
            writer.WriteField(2.5, formatProvider: CultureInfo.InvariantCulture);
            writer.EndRow();
        }

        Assert.Equal("\"1,5\",2.5\n", output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteFloatingPointNumbers(bool utf8)
    {
        // Doubles and floats are written with the text of ToString with the invariant culture, with an exponent when it writes one
        const string Expected = "0.30000000000000004,1.5E-07,1E+17,10000000000000000,-0,0.1,0.33333334,1.5E+09,-0\n";
        var options = new CsvWriterOptions { NewLine = "\n" };
        string text;
        if (utf8)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = Utf8CsvWriter.Create(buffer, options))
            {
                writer.WriteField(0.30000000000000004);
                writer.WriteField(1.5e-7);
                writer.WriteField(1e17);
                writer.WriteField(1e16);
                writer.WriteField(-0.0);
                writer.WriteField(0.1f);
                writer.WriteField(1f / 3);
                writer.WriteField(1.5e9f);
                writer.WriteField(-0f);
                writer.EndRow();
            }

            text = Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        else
        {
            var builder = new StringBuilder();
            using (var writer = CsvWriter.Create(builder, options))
            {
                writer.WriteField(0.30000000000000004);
                writer.WriteField(1.5e-7);
                writer.WriteField(1e17);
                writer.WriteField(1e16);
                writer.WriteField(-0.0);
                writer.WriteField(0.1f);
                writer.WriteField(1f / 3);
                writer.WriteField(1.5e9f);
                writer.WriteField(-0f);
                writer.EndRow();
            }

            text = builder.ToString();
        }

        Assert.Equal(Expected, text);
    }

    [Fact]
    public void FlushWritesToTarget()
    {
        using var stringWriter = new StringWriter();
        using var writer = CsvWriter.Create(stringWriter, leaveOpen: true);
        writer.WriteRow("a");
        Assert.Equal("", stringWriter.ToString());
        writer.Flush();
        Assert.Equal("a\r\n", stringWriter.ToString());
    }

    [Theory]
    [InlineData(',', ',', "\n")]
    [InlineData('\n', '"', "\n")]
    [InlineData(',', '"', ",")]
    [InlineData(',', '"', "")]
    public void InvalidOptions(char separator, char quote, string newLine)
    {
        Assert.Throws<ArgumentException>(() => CsvWriter.Create(new StringBuilder(), new CsvWriterOptions { Separator = separator, Quote = quote, NewLine = newLine }));
    }

    [Fact]
    public void RoundTrip_SpecialCharacters()
    {
        string?[][] rows =
        [
            ["a", "b,c", "d\"e", "f\r\ng", "h\ri", "j\nk"],
            ["", "\"", "\"\"", ",", "\r\n", " "],
            [""],
            ["😀", "é", "x"],
        ];

        foreach (var utf8 in (bool[])[false, true])
        {
            string text;
            if (utf8)
            {
                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = Utf8CsvWriter.Create(buffer))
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
                var output = new StringBuilder();
                using (var writer = CsvWriter.Create(output))
                {
                    foreach (var row in rows)
                    {
                        writer.WriteRow(row);
                    }
                }

                text = output.ToString();
            }

            using var reader = CsvReader.CreateFromString(text, new CsvReaderOptions { HasHeaderRow = false });
            var actual = new List<string[]>();
            while (reader.Read())
            {
                actual.Add(reader.Current.ToStringArray());
            }

            Assert.Equal(rows.Select(row => string.Join("|", row)), actual.Select(row => string.Join("|", row)));
        }
    }

    [Fact]
    public void CommentCharacter()
    {
        #region CsvWriter_CommentCharacter
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { CommentCharacter = '#', NewLine = "\n" }))
        {
            writer.WriteRow("#1", "#2"); // Only the first value of a row can start a comment
            writer.WriteRow("3", "#4");
        }

        Assert.Equal("\"#1\",#2\n3,#4\n", output.ToString());
        #endregion
    }

    [Fact]
    public void CommentCharacter_SameAsReference()
    {
        string[] values = ["", "#", "#a", "a#", "'#", "=1", "-1", "1", "#,\"", "#\n", "#é", "é#", "#" + new string('a', 100), "# 😀"];
        foreach (var quoteMode in (CsvQuoteMode[])[CsvQuoteMode.AsNeeded, CsvQuoteMode.Always])
        {
            foreach (var comment in (char?[])['#', '\'', '=', '-', '1', 'a', null])
            {
                foreach (var escapeFormulas in (bool[])[false, true])
                {
                    foreach (var separator in (char[])[',', '\''])
                    {
                        if (separator == comment)
                            continue;

                        var options = new CsvWriterOptions { CommentCharacter = comment, QuoteMode = quoteMode, EscapeFormulas = escapeFormulas, Separator = separator };
                        foreach (var first in values)
                        {
                            foreach (var second in values)
                            {
                                string[] row = [first, second];
                                var expected = Reference(row, options) + Reference(row, options);
                                var text = WriteRows([row, row], options);
                                Assert.Equal(expected, text);
                                Assert.Equal(expected, WriteUtf8Rows([row, row], options, utf8Values: false));
                                Assert.Equal(expected, WriteUtf8Rows([row, row], options, utf8Values: true));

                                var expectedRow = string.Join('|', row.Select(value => escapeFormulas && value is ['=' or '-', ..] ? "'" + value : value));
                                Assert.Equal([expectedRow, expectedRow], ReadRows(text, new CsvReaderOptions { CommentCharacter = comment, Separator = separator, HasHeaderRow = false }));
                            }
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void CommentCharacter_FormattedValues()
    {
        foreach (var comment in (char[])['1', '-', '2', 'T'])
        {
            var options = new CsvWriterOptions { CommentCharacter = comment, NewLine = "\n" };
            var output = new StringBuilder();
            using (var writer = CsvWriter.Create(output, options))
            {
                writer.WriteField(1);
                writer.WriteField(1);
                writer.EndRow();
                writer.WriteField(-1.5m);
                writer.EndRow();
                writer.WriteField(2d);
                writer.EndRow();
            }

            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = Utf8CsvWriter.Create(buffer, options))
            {
                writer.WriteField(1);
                writer.WriteField(1);
                writer.EndRow();
                writer.WriteField(-1.5m);
                writer.EndRow();
                writer.WriteField(2d);
                writer.EndRow();
            }

            var expected = string.Concat(Reference(["1", "1"], options), Reference(["-1.5"], options), Reference(["2"], options));
            Assert.Equal(expected, output.ToString());
            Assert.Equal(expected, Encoding.UTF8.GetString(buffer.WrittenSpan));
        }
    }

    [Theory]
    [InlineData('"', CsvQuoteMode.Never)]
    [InlineData(null, CsvQuoteMode.AsNeeded)]
    [InlineData(null, CsvQuoteMode.Always)]
    public void CommentCharacter_WithoutQuotes(char? quote, CsvQuoteMode quoteMode)
    {
        // The row cannot be written: it is not started, and the writer can write the next row
        var options = new CsvWriterOptions { CommentCharacter = '#', Quote = quote, QuoteMode = quoteMode, NewLine = "\n" };
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, options))
        {
            writer.WriteRow("a", "#");
            Assert.Throws<CsvException>(() => writer.WriteField("#a"));
            writer.WriteRow("b");
        }

        Assert.Equal("a,#\nb\n", output.ToString());

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = Utf8CsvWriter.Create(buffer, options))
        {
            writer.WriteRow("a", "#");
            Assert.Throws<CsvException>(() => writer.WriteField("#a"));
            Assert.Throws<CsvException>(() => writer.WriteField("#é"u8));
            writer.WriteRow("b");
        }

        Assert.Equal("a,#\nb\n", Encoding.UTF8.GetString(buffer.WrittenSpan));

        // A number
        var builder = new StringBuilder();
        using (var writer = CsvWriter.Create(builder, options with { CommentCharacter = '-' }))
        {
            Assert.Throws<CsvException>(() => writer.WriteField(-1));
            writer.WriteField(1);
            writer.WriteField(-1);
            writer.EndRow();
        }

        Assert.Equal("1,-1\n", builder.ToString());
    }

    [Theory]
    [InlineData('\r')]
    [InlineData('\n')]
    [InlineData(',')]
    [InlineData('"')]
    [InlineData('|')]
    public void CommentCharacter_Invalid(char comment)
    {
        Assert.Throws<ArgumentException>(() => CsvWriter.Create(new StringBuilder(), new CsvWriterOptions { CommentCharacter = comment, NewLine = "|\n" }));
    }

    [Fact]
    public void CommentCharacter_InvalidUtf8()
    {
        Assert.Throws<ArgumentException>(() => Utf8CsvWriter.Create(new MemoryStream(), new CsvWriterOptions { CommentCharacter = 'é' }));
    }

    [Theory]
    [InlineData(CsvQuoteMode.AsNeeded)]
    [InlineData(CsvQuoteMode.Always)]
    public void EscapeFormulas_PrefixIsSeparator(CsvQuoteMode quoteMode)
    {
        foreach (var bufferSize in (int[])[1, 1024])
        {
            var options = new CsvWriterOptions { Separator = '\'', EscapeFormulas = true, QuoteMode = quoteMode, BufferSize = bufferSize };
            string[] row = ["=1", "+é", "a", "-\"x\"", "@'"];
            var expected = quoteMode is CsvQuoteMode.Always ? "\"'=1\"'\"'+é\"'\"a\"'\"'-\"\"x\"\"\"'\"'@'\"\r\n" : "\"'=1\"'\"'+é\"'a'\"'-\"\"x\"\"\"'\"'@'\"\r\n";
            Assert.Equal(expected, WriteRows([row], options));
            Assert.Equal(expected, WriteUtf8Rows([row], options, utf8Values: false));
            Assert.Equal(expected, WriteUtf8Rows([row], options, utf8Values: true));
            Assert.Equal(["'=1|'+é|a|'-\"x\"|'@'"], ReadRows(expected, new CsvReaderOptions { Separator = '\'', HasHeaderRow = false }));
        }
    }

    [Theory]
    [InlineData('\'', null, CsvQuoteMode.AsNeeded, "\n")]
    [InlineData('\'', '"', CsvQuoteMode.Never, "\n")]
    [InlineData(',', null, CsvQuoteMode.AsNeeded, "'\n")]
    [InlineData(',', '"', CsvQuoteMode.Never, "'\n")]
    [InlineData(',', null, CsvQuoteMode.AsNeeded, "\n")]
    [InlineData(',', '"', CsvQuoteMode.Never, "\n")]
    public void EscapeFormulas_ValuesCannotBeQuoted(char separator, char? quote, CsvQuoteMode quoteMode, string newLine)
    {
        var options = new CsvWriterOptions { Separator = separator, Quote = quote, QuoteMode = quoteMode, NewLine = newLine, EscapeFormulas = true };
        Assert.Throws<ArgumentException>(() => CsvWriter.Create(new StringBuilder(), options));
        Assert.Throws<ArgumentException>(() => Utf8CsvWriter.Create(new MemoryStream(), options));
        Assert.StartsWith("=1", WriteRows([["=1"]], options with { EscapeFormulas = false }));
    }

    [Fact]
    public void EscapeFormulas_FormattedValues()
    {
        // The numbers, the dates, the Boolean values and the enumerations are written as they are. The other types can write any text.
        var options = new CsvWriterOptions { EscapeFormulas = true, NewLine = "\n" };
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, options))
        {
            Write(writer.WriteField, writer.WriteField, writer.WriteField, writer.WriteField, writer.WriteField, writer.EndRow);
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = Utf8CsvWriter.Create(buffer, options))
        {
            Write(writer.WriteField, writer.WriteField, writer.WriteField, writer.WriteField, writer.WriteField, writer.EndRow);
        }

        const string Expected = "-1,-1.5,-01:00:00,'=1+1,'+\n";
        Assert.Equal(Expected, output.ToString());
        Assert.Equal(Expected, Encoding.UTF8.GetString(buffer.WrittenSpan));

        static void Write(WriteFormatted<int> writeInt32, WriteFormatted<double> writeDouble, WriteFormatted<TimeSpan> writeTimeSpan, WriteFormatted<FormattableText> writeText, WriteFormatted<char> writeChar, Action endRow)
        {
            writeInt32(-1);
            writeDouble(-1.5);
            writeTimeSpan(TimeSpan.FromHours(-1));
            writeText(new FormattableText("=1+1"));
            writeChar('+');
            endRow();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    public void WriteField_FormatThrows(int bufferSize)
    {
        // The row is as it was before the value: the value is not written, nor its separator
        var options = new CsvWriterOptions { NewLine = "\n", BufferSize = bufferSize };
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, options))
        {
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            writer.WriteField("a");
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            Assert.Throws<InvalidOperationException>(() => writer.WriteField(new FormattableText(null)));
            writer.WriteField("");
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            writer.WriteField("b");
            writer.EndRow();
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            writer.WriteRow("");
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = Utf8CsvWriter.Create(buffer, options))
        {
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            writer.WriteField("a");
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            Assert.Throws<InvalidOperationException>(() => writer.WriteField(new FormattableText(null)));
            writer.WriteField("");
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            writer.WriteField("b");
            writer.EndRow();
            Assert.Throws<FormatException>(() => writer.WriteField(1, "Q"));
            writer.WriteRow("");
        }

        Assert.Equal("a,,b\n\"\"\n", output.ToString());
        Assert.Equal("a,,b\n\"\"\n", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void QuoteOuterSpaces()
    {
        #region CsvWriter_QuoteOuterSpaces
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, new CsvWriterOptions { QuoteOuterSpaces = true, NewLine = "\n" }))
        {
            writer.WriteRow(" a", "b ", "c d");
        }

        Assert.Equal("\" a\",\"b \",c d\n", output.ToString());

        // The reader removes the spaces around the values, and keeps the quoted ones
        using var reader = CsvReader.CreateFromString(output.ToString(), new CsvReaderOptions { HasHeaderRow = false, Trim = CsvTrimOptions.Outer });
        Assert.True(reader.Read());
        Assert.Equal([" a", "b ", "c d"], reader.Current.ToStringArray());
        #endregion
    }

    [Fact]
    public void QuoteOuterSpaces_SameAsReference()
    {
        string[] values = ["", " ", "  ", " a", "a ", " a ", "a b", "é ", " é", "\ta", "\u00A0a", " =1", "= ", " \"", new string('a', 40) + " "];
        foreach (var escapeFormulas in (bool[])[false, true])
        {
            foreach (var separator in (char[])[',', ' '])
            {
                foreach (var quoteMode in Enum.GetValues<CsvQuoteMode>())
                {
                    if (escapeFormulas && quoteMode is CsvQuoteMode.Never)
                        continue;

                    var options = new CsvWriterOptions { QuoteOuterSpaces = true, EscapeFormulas = escapeFormulas, Separator = separator, QuoteMode = quoteMode };
                    foreach (var value in values)
                    {
                        string[] row = [value, value];
                        var expected = Reference(row, options);
                        Assert.Equal(expected, WriteRows([row], options));
                        Assert.Equal(expected, WriteUtf8Rows([row], options, utf8Values: false));
                        Assert.Equal(expected, WriteUtf8Rows([row], options, utf8Values: true));
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    public void ByteOrderMarkCharacter(int bufferSize)
    {
        // Only the first value of the data is quoted: a reader skips a byte order mark at the start of the data
        var options = new CsvWriterOptions { NewLine = "\n", BufferSize = bufferSize };
        string[][] rows = [["\uFEFFa", "\uFEFFb"], ["\uFEFFc", "d"]];
        const string Expected = "\"\uFEFFa\",\uFEFFb\n\uFEFFc,d\n";
        Assert.Equal(Expected, WriteRows(rows, options));
        Assert.Equal(Expected, WriteUtf8Rows(rows, options, utf8Values: false));
        Assert.Equal(Expected, WriteUtf8Rows(rows, options, utf8Values: true));
        foreach (var kind in (bool[])[false, true])
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Expected));
            using var reader = kind ? CsvReader.Create(stream, options: new CsvReaderOptions { HasHeaderRow = false }) : CsvReader.CreateFromString(Expected, new CsvReaderOptions { HasHeaderRow = false });
            foreach (var row in rows)
            {
                Assert.True(reader.Read());
                Assert.Equal(row, reader.Current.ToStringArray());
            }
        }

        // An empty first value, and a formatted value
        Assert.Equal(",\uFEFFa\n", WriteRows([["", "\uFEFFa"]], options));
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, options))
        {
            writer.WriteField(new FormattableText("\uFEFF"));
            writer.EndRow();
        }

        Assert.Equal("\"\uFEFF\"\n", output.ToString());

        // The value cannot be quoted
        Assert.Equal("\uFEFFa,\uFEFFb\n\uFEFFc,d\n", WriteRows(rows, options with { Quote = null }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The test disposes the writer")]
    public async Task Dispose_AfterFailedWrite(bool utf8)
    {
        // The stream has received a part of the buffer: the buffer is not written again
        foreach (var async in (bool[])[false, true])
        {
            using var stream = new FailingStream();
            var options = new CsvWriterOptions { NewLine = "\n", BufferSize = 4 };
            var utf16Writer = utf8 ? null : CsvWriter.Create(new StreamWriter(stream, bufferSize: 1) { AutoFlush = true }, options, leaveOpen: true);
            var utf8Writer = utf8 ? Utf8CsvWriter.Create(stream, options, leaveOpen: true) : null;
            if (async)
            {
                await Assert.ThrowsAsync<IOException>(async () => await (utf8Writer?.WriteRowAsync(["abcdef"]) ?? utf16Writer!.WriteRowAsync(["abcdef"])));
                await (utf8Writer?.DisposeAsync() ?? utf16Writer!.DisposeAsync());
            }
            else
            {
                Assert.Throws<IOException>(() =>
                {
                    utf8Writer?.WriteRow("abcdef");
                    utf16Writer?.WriteRow("abcdef");
                });
                utf8Writer?.Dispose();
                utf16Writer?.Dispose();
            }

            Assert.Equal(1, stream.WriteCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The test disposes the writer")]
    public async Task Dispose_AfterFailedFlush(bool utf8)
    {
        // The stream accepts the data, and fails when it sends it: it is not flushed again
        foreach (var async in (bool[])[false, true])
        {
            using var stream = new FailingFlushStream();
            var utf16Writer = utf8 ? null : CsvWriter.Create(new StreamWriter(stream), leaveOpen: true);
            var utf8Writer = utf8 ? Utf8CsvWriter.Create(stream, leaveOpen: true) : null;
            utf8Writer?.WriteRow("abcdef");
            utf16Writer?.WriteRow("abcdef");
            if (async)
            {
                await Assert.ThrowsAsync<IOException>(() => utf8Writer?.FlushAsync() ?? utf16Writer!.FlushAsync());
                await (utf8Writer?.DisposeAsync() ?? utf16Writer!.DisposeAsync());
            }
            else
            {
                Assert.Throws<IOException>(() =>
                {
                    utf8Writer?.Flush();
                    utf16Writer?.Flush();
                });
                utf8Writer?.Dispose();
                utf16Writer?.Dispose();
            }

            Assert.Equal(1, stream.FlushCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The test disposes the writer")]
    public async Task Dispose_AfterFlushAsyncWithCanceledToken(bool utf8)
    {
        // The flush has not started: the data is sent when the writer is disposed, whether it is in the buffer or already in the stream
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        foreach (var bufferSize in (int[])[1, 4096])
        {
            using var stream = new MemoryStream();
            var options = new CsvWriterOptions { NewLine = "\n", BufferSize = bufferSize };
            var utf16Writer = utf8 ? null : CsvWriter.Create(new StreamWriter(stream), options, leaveOpen: true);
            var utf8Writer = utf8 ? Utf8CsvWriter.Create(stream, options, leaveOpen: true) : null;
            utf8Writer?.WriteRow("abcdef");
            utf16Writer?.WriteRow("abcdef");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => utf8Writer?.FlushAsync(cts.Token) ?? utf16Writer!.FlushAsync(cts.Token));
            await (utf8Writer?.DisposeAsync() ?? utf16Writer!.DisposeAsync());
            Assert.Equal("abcdef\n", Encoding.UTF8.GetString(stream.ToArray()));
        }
    }

    [Fact]
    public void FileBufferSize()
    {
        // A larger buffer is used for the files, unless the caller sets the size
        Assert.Equal(CsvReaderOptions.FileBufferSize, CsvWriterOptions.Default.ForFile().BufferSize);
        Assert.Equal(CsvReaderOptions.FileBufferSize, CsvReaderOptions.Default.ForFile().BufferSize);
        Assert.Equal(16 * 1024, CsvWriterOptions.Default.BufferSize);
        Assert.Equal(16 * 1024, CsvReaderOptions.Default.BufferSize);
        foreach (var size in (int[])[1, 16 * 1024, 1024 * 1024])
        {
            Assert.Equal(size, new CsvWriterOptions { BufferSize = size }.ForFile().BufferSize);
            Assert.Equal(size, new CsvReaderOptions { BufferSize = size }.ForFile().BufferSize);
        }
    }

    private delegate void WriteFormatted<T>(T value, ReadOnlySpan<char> format = default, IFormatProvider? formatProvider = null);

    // Writes its text, or throws without text
    private readonly struct FormattableText(string? text) : ISpanFormattable, IUtf8SpanFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => text ?? throw new InvalidOperationException();

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        {
            charsWritten = 0;
            if (!ToString(null, provider).TryCopyTo(destination))
                return false;

            charsWritten = text!.Length;
            return true;
        }

        public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
            => Encoding.UTF8.TryGetBytes(ToString(null, provider), utf8Destination, out bytesWritten);
    }

    private sealed class FailingFlushStream : MemoryStream
    {
        public int FlushCount { get; private set; }

        public override void Flush()
        {
            FlushCount++;
            throw new IOException("Flush");
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushCount++;
            return Task.FromException(new IOException("Flush"));
        }
    }

    private sealed class FailingStream : MemoryStream
    {
        public int WriteCount { get; private set; }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            WriteCount++;
            throw new IOException("Write");
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            return ValueTask.FromException(new IOException("Write"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WriteRowAsync_CanceledToken(bool utf8)
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        using var stream = new MemoryStream();
        await using var utf16Writer = utf8 ? null : CsvWriter.Create(stream, leaveOpen: true);
        await using var utf8Writer = utf8 ? Utf8CsvWriter.Create(stream, leaveOpen: true) : null;

        WriteField("a");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await WriteRowAsync(["b", "c"], cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await EndRowAsync(cts.Token));
        WriteField("d");
        await EndRowAsync(CancellationToken.None);

        // Canceled while the values are enumerated: the values written before are removed, whatever the size of the buffer
        using var enumerationCts = new CancellationTokenSource();
        var count = 0;
        WriteField("e");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await WriteRowAsync(Values(), enumerationCts.Token));
        Assert.Equal(5001, count);
        await WriteRowAsync(["f"], CancellationToken.None);

        // Canceled after the last value
        using var lastCts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await WriteRowAsync(LastValue(), lastCts.Token));
        await WriteRowAsync(["g"], CancellationToken.None);

        await (utf8Writer?.DisposeAsync() ?? utf16Writer!.DisposeAsync());
        Assert.Equal("a,d\r\ne,f\r\ng\r\n", Encoding.UTF8.GetString(stream.ToArray()));

        IEnumerable<string?> Values()
        {
            for (var i = 0; i < 10_000; i++)
            {
                count++;
                if (i == 5000)
                {
                    enumerationCts.Cancel();
                }

                yield return "value";
            }
        }

        IEnumerable<string?> LastValue()
        {
            yield return "value";
            lastCts.Cancel();
        }

        void WriteField(string value)
        {
            utf16Writer?.WriteField(value);
            utf8Writer?.WriteField(value);
        }

        ValueTask WriteRowAsync(IEnumerable<string?> values, CancellationToken cancellationToken) => utf8Writer?.WriteRowAsync(values, cancellationToken) ?? utf16Writer!.WriteRowAsync(values, cancellationToken);

        ValueTask EndRowAsync(CancellationToken cancellationToken) => utf8Writer?.EndRowAsync(cancellationToken) ?? utf16Writer!.EndRowAsync(cancellationToken);
    }

    private static string WriteRows(string[][] rows, CsvWriterOptions options)
    {
        var output = new StringBuilder();
        using (var writer = CsvWriter.Create(output, options))
        {
            foreach (var row in rows)
            {
                writer.WriteRow(row);
            }
        }

        return output.ToString();
    }

    [Theory]
    [InlineData(CsvQuoteMode.AsNeeded, "\"", ',')]
    [InlineData(CsvQuoteMode.Always, "\"", ',')]
    [InlineData(CsvQuoteMode.AsNeeded, "'", '\0')]
    [InlineData(CsvQuoteMode.Always, "\0", ';')]
    public void WriteRow_SpecialCharactersAtAllPositions(CsvQuoteMode quoteMode, string quote, char separator)
    {
        // Values of every length, around the lengths of the vectors and of the parts of the long values, without special character, or with one at each
        // position. The values are written by the loop of the rows, and one by one.
        foreach (var length in (int[])[.. Enumerable.Range(0, 40), 63, 64, 65, 255, 256, 257, 4095, 4096, 4097, 8200])
        {
            var values = new List<string> { new('a', length), new('é', length), new(quote[0], length) };
            var step = 1 + (length / 20);
            for (var position = 0; position < length; position += step)
            {
                foreach (var special in (char[])[separator, quote[0], '\r', '\n', 'é', '日', '\u0122', '\uD800'])
                {
                    values.Add(new string('a', position) + special + new string('b', length - position - 1));
                }

                values.Add(new string('a', position) + new string(quote[0], length - position));
            }

            string[] row = [.. values];
            var options = new CsvWriterOptions { QuoteMode = quoteMode, Quote = quote[0], Separator = separator, NewLine = "\n", BufferSize = 16 };
            var expected = string.Join(separator, row.Select(Escape)) + "\n";
            foreach (var oneByOne in (bool[])[false, true])
            {
                var builder = new StringBuilder();
                using (var writer = CsvWriter.Create(builder, options))
                {
                    if (oneByOne)
                    {
                        foreach (var value in row)
                        {
                            writer.WriteField(value);
                        }

                        writer.EndRow();
                    }
                    else
                    {
                        writer.WriteRow(row);
                    }
                }

                Assert.Equal(expected, builder.ToString(), $"Length: {length}; one by one: {oneByOne}");

                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = Utf8CsvWriter.Create(buffer, options))
                {
                    if (oneByOne)
                    {
                        foreach (var value in row)
                        {
                            writer.WriteField(value);
                        }

                        writer.EndRow();
                    }
                    else
                    {
                        writer.WriteRow(row);
                    }
                }

                Assert.True(buffer.WrittenSpan.SequenceEqual(Encoding.UTF8.GetBytes(expected)), $"UTF-8; length: {length}; one by one: {oneByOne}");
            }
        }

        string Escape(string value)
        {
            var needsQuotes = quoteMode is CsvQuoteMode.Always || value.AsSpan().ContainsAny([separator, quote[0], '\r', '\n']);
            return needsQuotes ? quote + value.Replace(quote, quote + quote, StringComparison.Ordinal) + quote : value;
        }
    }

    [Fact]
    public void WriteFields_EmptyValuesAndDisposedWriter()
    {
        var builder = new StringBuilder();
        var writer = CsvWriter.Create(builder, new CsvWriterOptions { NewLine = "\n" });
        writer.WriteRow("a", "b");
        writer.WriteRow("");
        writer.WriteRow([null]);
        writer.WriteRow("", null);
        writer.WriteFields("c", "");
        writer.WriteFields(ReadOnlySpan<string?>.Empty);
        writer.WriteField("d");
        writer.WriteFields("e,f", "");
        writer.EndRow();
        writer.WriteRow(ReadOnlySpan<string?>.Empty);
        writer.Dispose();

        Assert.Equal("a,b\n\"\"\n\"\"\n,\nc,,d,\"e,f\",\n\n", builder.ToString());
        Assert.Throws<ObjectDisposedException>(() => writer.WriteFields("a", "b"));
    }

    private static string WriteUtf8Rows(string[][] rows, CsvWriterOptions options, bool utf8Values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = Utf8CsvWriter.Create(buffer, options))
        {
            foreach (var row in rows)
            {
                foreach (var value in row)
                {
                    if (utf8Values)
                    {
                        writer.WriteField(Encoding.UTF8.GetBytes(value));
                    }
                    else
                    {
                        writer.WriteField(value);
                    }
                }

                writer.EndRow();
            }
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static List<string> ReadRows(string text, CsvReaderOptions options)
    {
        using var reader = CsvReader.CreateFromString(text, options);
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(string.Join('|', reader.Current.ToStringArray()));
        }

        return rows;
    }

    [Fact]
    public void LongValues_CharacterThatRequiresQuotesAtAnyPosition()
    {
        // The long values are checked by blocks of vectors, and the last block overlaps the previous one
        foreach (var length in (int[])[255, 256, 257, 383, 384, 512, 513, 1023, 1025])
        {
            var plain = new string('\u0122', length); // The low byte is the one of the quote
            Assert.Equal((plain + ",b\n", plain + ",b\n"), Write(plain));
            var special = new char[] { ',', '"', '\r', '\n' };
            for (var position = 0; position < length; position++)
            {
                var c = special[position % special.Length];
                var value = string.Concat(plain.AsSpan(0, position), [c], plain.AsSpan(position + 1));
                var expected = "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\",b\n";
                Assert.Equal((expected, expected), Write(value));
            }
        }

        static (string Utf16, string Utf8) Write(string value)
        {
            var options = new CsvWriterOptions { NewLine = "\n" };
            using var output = new StringWriter();
            using (var writer = CsvWriter.Create(output, options))
            {
                writer.WriteField(value);
                writer.WriteField("b");
                writer.EndRow();
            }

            var utf8Output = new System.Buffers.ArrayBufferWriter<byte>();
            using (var writer = Utf8CsvWriter.Create(utf8Output, options))
            {
                writer.WriteField(Encoding.UTF8.GetBytes(value));
                writer.WriteField("b");
                writer.EndRow();
            }

            return (output.ToString(), Encoding.UTF8.GetString(utf8Output.WrittenSpan));
        }
    }
}
