using System.Reflection;
using System.Text;
using Meziantou.Framework.Csv.Internals;
using Meziantou.Framework.Csv.Serialization;

namespace Meziantou.Framework.Csv.Tests;

public class CsvReaderTests
{
    public enum ReaderKind
    {
        Utf16Memory,
        Utf16TextReader,
        Utf16ChunkedTextReader,
        Utf8Memory,
        Utf8Stream,
        Utf8ChunkedStream,
    }

    public static TheoryData<ReaderKind, int> ReaderKinds()
    {
        var data = new TheoryData<ReaderKind, int>();
        foreach (var kind in Enum.GetValues<ReaderKind>())
        {
            foreach (var vectorSize in (int[])[0, 16, 32, 64])
            {
                data.Add(kind, vectorSize);
            }
        }

        return data;
    }

    [Fact]
    public void Read()
    {
        #region CsvReader_Read
        using var reader = CsvReader.CreateFromString("""
            Name,Age
            Alice,30
            Bob,25
            """);

        var lines = new List<string>();
        while (reader.Read())
        {
            var record = reader.Current;
            lines.Add($"{record["Name"].Span} is {record["Age"].Parse<int>()} years old");
        }

        Assert.Equal(["Alice is 30 years old", "Bob is 25 years old"], lines);
        #endregion
    }

    [Fact]
    public void Utf8Read()
    {
        #region Utf8CsvReader_Read
        using var stream = new MemoryStream("Name,Age\nAlice,30\nBob,25"u8.ToArray());
        using var reader = Utf8CsvReader.Create(stream);

        var totalAge = 0;
        var names = new List<string>();
        foreach (var record in reader)
        {
            names.Add(record["Name"].ToString());
            totalAge += record["Age"].Parse<int>(); // Parses the UTF-8 bytes, without decoding them
        }

        Assert.Equal(["Alice", "Bob"], names);
        Assert.Equal(55, totalAge);
        #endregion
    }

    [Fact]
    public async Task ReadFile()
    {
        await File.WriteAllTextAsync("people.csv", "Name,Age\nAlice,30\nBob,25\n");
        try
        {
            #region CsvReader_ReadFile
            await using var reader = CsvReader.CreateFromFile("people.csv");

            var names = new List<string>();
            var totalAge = 0;
            while (await reader.ReadAsync())
            {
                var record = reader.Current;
                names.Add(record["Name"].ToString());
                totalAge += record["Age"].Parse<int>();
            }

            Assert.Equal(["Alice", "Bob"], names);
            Assert.Equal(55, totalAge);
            #endregion
        }
        finally
        {
            File.Delete("people.csv");
        }
    }

    [Fact]
    public void ReadWithoutHeader()
    {
        #region CsvReader_ReadWithoutHeader
        var options = new CsvReaderOptions { HasHeaderRow = false };
        using var reader = CsvReader.CreateFromString("""
            Alice,30,New York
            Bob,25,London
            """, options);

        var lines = new List<string>();
        foreach (var record in reader)
        {
            lines.Add($"{record[0].Span}, {record[1].Span}, {record[^1].Span}");
        }

        Assert.Equal(["Alice, 30, New York", "Bob, 25, London"], lines);
        #endregion
    }

    [Fact]
    public void ReadWithHeader()
    {
        #region CsvReader_ReadWithHeader
        using var reader = CsvReader.CreateFromString("""
            Name,Age
            Alice,30
            """);

        Assert.True(reader.Read());
        var record = reader.Current;

        // The header row is read with the first record
        Assert.Equal(["Name", "Age"], reader.Header!.ColumnNames);
        Assert.Equal(1, reader.Header.IndexOf("Age"));

        // Access by column name or by index
        Assert.Equal("Alice", record["Name"].ToString());
        Assert.Equal("30", record[1].ToString());

        // TryGetField returns false for a column the header does not have
        Assert.False(record.TryGetField("City", out _));

        Assert.False(reader.Read());
        #endregion
    }

    [Fact]
    public void ReadSpans()
    {
        #region CsvReader_ReadSpans
        using var reader = CsvReader.CreateFromString("Id,Amount\n1,10.5\n2,20.25");

        var total = 0m;
        while (reader.Read())
        {
            // The values are slices of the buffer of the reader: reading them does not allocate
            ReadOnlySpan<char> amount = reader.Current["Amount"].Span;
            total += decimal.Parse(amount, CultureInfo.InvariantCulture);
        }

        Assert.Equal(30.75m, total);
        #endregion
    }

    [Fact]
    public void CustomSeparatorAndQuote()
    {
        #region CsvReader_CustomSeparatorAndQuote
        var options = new CsvReaderOptions
        {
            Separator = '\t',      // Tab-separated
            Quote = '\'',          // Single quote instead of double quote
        };
        using var reader = CsvReader.CreateFromString("Name\tComment\nAlice\t'Tab\tand ''quote'''", options);

        Assert.True(reader.Read());
        Assert.Equal("Alice", reader.Current["Name"].ToString());
        Assert.Equal("Tab\tand 'quote'", reader.Current["Comment"].ToString());
        #endregion
    }

    [Fact]
    public void DetectSeparator()
    {
        #region CsvReader_DetectSeparator
        var options = new CsvReaderOptions { Separator = null };
        using var reader = CsvReader.CreateFromString("Name;Age\nAlice;30", options);

        Assert.True(reader.Read());
        Assert.Equal(';', reader.Separator);
        Assert.Equal("30", reader.Current["Age"].ToString());
        #endregion
    }

    [Fact]
    public void QuotedValues()
    {
        #region CsvReader_QuotedValues
        using var reader = CsvReader.CreateFromString(""""
            "Value with, comma","Normal value","Value with ""quotes""","Multi-line
            value"
            """", new CsvReaderOptions { HasHeaderRow = false });

        Assert.True(reader.Read());
        var record = reader.Current;
        Assert.Equal("Value with, comma", record[0].ToString());
        Assert.Equal("Normal value", record[1].ToString());
        Assert.Equal("Value with \"quotes\"", record[2].ToString());
        Assert.Equal("Multi-line\nvalue", record[3].ToString(), ignoreLineEndingDifferences: true);
        Assert.True(record[0].IsQuoted);
        Assert.Equal("\"Value with, comma\"", record[0].RawSpan.ToString());
        #endregion
    }

    [Fact]
    public void BlankLinesAndShortRows()
    {
        #region CsvReader_BlankLinesAndShortRows
        using var reader = CsvReader.CreateFromString("Name,Age,City\nAlice,30\n\nBob,25,London");

        Assert.True(reader.Read());
        var alice = reader.Current;
        Assert.Equal(2, alice.ColumnCount);
        Assert.False(alice.TryGetField("City", out _)); // The record has no value for this column

        Assert.True(reader.Read());
        Assert.Equal(0, reader.Current.ColumnCount); // An empty line is a record without columns

        Assert.True(reader.Read());
        Assert.Equal("London", reader.Current["City"].ToString());
        #endregion
    }

    [Fact]
    public void SkipEmptyLinesAndComments()
    {
        #region CsvReader_CommentsAndEmptyLines
        var options = new CsvReaderOptions
        {
            CommentCharacter = '#',
            SkipEmptyLines = true,
        };
        using var reader = CsvReader.CreateFromString("""
            # Exported on 2026-11-21
            Name,Age

            Alice,30
            # Bob left
            Charlie,35
            """, options);

        var names = new List<string>();
        foreach (var record in reader)
        {
            names.Add(record["Name"].ToString());
        }

        Assert.Equal(["Alice", "Charlie"], names);
        #endregion
    }

    [Fact]
    public void Trim()
    {
        #region CsvReader_Trim
        var options = new CsvReaderOptions { HasHeaderRow = false, Trim = CsvTrimOptions.All };
        using var reader = CsvReader.CreateFromString("  a  , \" b,c \" ,d", options);

        Assert.True(reader.Read());
        Assert.Equal(["a", "b,c", "d"], reader.Current.ToStringArray());
        #endregion
    }

    [Fact]
    public void Strict()
    {
        #region CsvReader_Strict
        var options = new CsvReaderOptions { HasHeaderRow = false, Strict = true };
        using var reader = CsvReader.CreateFromString("a,b\"c\nd,e", options);

        var exception = Assert.Throws<CsvException>(() => reader.Read());
        Assert.Equal(1, exception.LineNumber);
        Assert.Equal(1, exception.ColumnIndex);

        // The next call skips the invalid record
        Assert.True(reader.Read());
        Assert.Equal(["d", "e"], reader.Current.ToStringArray());
        #endregion
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void ReadAfterError(ReaderKind kind, int vectorSize)
    {
        // The records after an error are the ones a handler that skips the malformed records gives, with the same positions
        string[] texts =
        [
            "a,b\"c\nd,e",
            "a\n\"b\"c\nd",
            "a\n\"b\"c\n\"d\ne\"\nf",
            "a\nb\"",
            "a\n\"b",
            "x\"\ny\"\nz\"\n",
            "a,b\nc\nd,e\nf,g,h\ni,j\n",
            "# x\n\na,\"b\"\"\nc\"d,e\n\nf\"\n# y\ng,h\n",
            "a\"b\"\"c\nd",
            string.Concat(Enumerable.Range(0, 200).Select(i => string.Create(CultureInfo.InvariantCulture, $"{i},{(i % 5 == 2 ? "x\"y" : i % 7 == 3 ? "\"x\"y,\"z\nz\"" : "\"v\"")}\n"))),
        ];

        foreach (var text in texts)
        {
            foreach (var terminator in (string[])["\n", "\r\n"])
            {
                foreach (var hasHeaderRow in (bool[])[false, true])
                {
                    foreach (var bufferSize in (int[])[1, 64, 4096])
                    {
                        var data = text.Replace("\n", terminator, StringComparison.Ordinal);
                        var options = new CsvReaderOptions { HasHeaderRow = hasHeaderRow, Strict = true, ValidateColumnCount = true, SkipEmptyLines = true, CommentCharacter = '#', VectorSize = vectorSize, BufferSize = bufferSize };
                        var expected = ReadWithErrors(data, kind, options with { BadDataHandler = _ => CsvBadDataAction.Skip }, out var noErrors);
                        var actual = ReadWithErrors(data, kind, options, out var errors);
                        Assert.Equal(expected, actual);
                        Assert.Equal(0, noErrors);
                        Assert.True(errors > 0);

                        // An exception of the handler is the same
                        Assert.Equal(expected, ReadWithErrors(data, kind, options with { BadDataHandler = _ => throw new CsvException("Handler") }, out var handlerErrors));
                        Assert.Equal(errors, handlerErrors);
                    }
                }
            }
        }

        static List<string> ReadWithErrors(string text, ReaderKind kind, CsvReaderOptions options, out int errors)
        {
            var records = new List<string>();
            errors = 0;
            var bytes = Encoding.UTF8.GetBytes(text);
            using var utf16Reader = kind switch
            {
                ReaderKind.Utf16Memory => CsvReader.CreateFromString(text, options),
                ReaderKind.Utf16TextReader => CsvReader.Create(new StringReader(text), options),
                ReaderKind.Utf16ChunkedTextReader => CsvReader.Create(new ChunkedTextReader(text), options),
                _ => null,
            };
            using var utf8Reader = kind switch
            {
                ReaderKind.Utf8Memory => Utf8CsvReader.Create(bytes, options),
                ReaderKind.Utf8Stream => Utf8CsvReader.Create(new MemoryStream(bytes), options),
                ReaderKind.Utf8ChunkedStream => Utf8CsvReader.Create(new ChunkedStream(bytes), options),
                _ => null,
            };
            while (true)
            {
                try
                {
                    if (!(utf16Reader?.Read() ?? utf8Reader!.Read()))
                        return records;
                }
                catch (CsvException)
                {
                    // There is no current record after an error
                    errors++;
                    Assert.True(errors <= text.Length + 1);
                    Assert.Throws<InvalidOperationException>(() => utf16Reader?.Current.ColumnCount ?? utf8Reader!.Current.ColumnCount);
                    continue;
                }

                var values = utf16Reader?.Current.ToStringArray() ?? utf8Reader!.Current.ToStringArray();
                records.Add(string.Create(CultureInfo.InvariantCulture, $"{utf16Reader?.LineNumber ?? utf8Reader!.LineNumber} {utf16Reader?.RowIndex ?? utf8Reader!.RowIndex} {Describe([values])}"));
            }
        }
    }

    [Fact]
    public void Positions()
    {
        #region CsvReader_Positions
        using var reader = CsvReader.CreateFromString("Name,Comment\nAlice,\"Two\nlines\"\nBob,unknown");

        var positions = new List<string>();
        while (reader.Read())
        {
            positions.Add($"record {reader.RowIndex} starts at line {reader.LineNumber}");
        }

        Assert.Equal(["record 0 starts at line 2", "record 1 starts at line 4"], positions);
        #endregion
    }

    [Fact]
    public void ParseValues()
    {
        #region CsvReader_ParseValues
        using var reader = CsvReader.CreateFromString("Id,Price,Day\n1,9.99,monday\nx,1,sunday");

        Assert.True(reader.Read());
        Assert.Equal(1, reader.Current["Id"].Parse<int>());
        Assert.Equal(9.99m, reader.Current["Price"].Parse<decimal>()); // Parsed with the invariant culture
        Assert.Equal(DayOfWeek.Monday, reader.Current["Day"].ParseEnum<DayOfWeek>()); // Names are matched ignoring case

        Assert.True(reader.Read());
        Assert.False(reader.Current["Id"].TryParse<int>(out _));
        var exception = Assert.Throws<CsvException>(() => reader.Current["Id"].Parse<int>());
        Assert.Equal(3, exception.LineNumber);
        Assert.Equal("Id", exception.ColumnName);
        #endregion
    }

    [Theory]
    [InlineData("Monday", DayOfWeek.Monday)]
    [InlineData("1", DayOfWeek.Monday)]
    [InlineData(" monday ", DayOfWeek.Monday)]
    [InlineData("999", (DayOfWeek)999)]
    [InlineData("-1", (DayOfWeek)(-1))]
    [InlineData("Unknown", null)]
    [InlineData("Monday, Tuesday", null)]
    [InlineData("Monday,Monday", null)]
    [InlineData("", null)]
    public void ParseEnum(string value, DayOfWeek? expected)
    {
        var options = new CsvReaderOptions { HasHeaderRow = false, Separator = '|' };
        using var reader = CsvReader.CreateFromString("x|" + value, options);
        using var utf8Reader = Utf8CsvReader.Create(Encoding.UTF8.GetBytes("x|" + value), options);
        Assert.True(reader.Read());
        Assert.True(utf8Reader.Read());
        if (expected is null)
        {
            Assert.Throws<CsvException>(() => reader.Current[1].ParseEnum<DayOfWeek>());
            Assert.Throws<CsvException>(() => utf8Reader.Current[1].ParseEnum<DayOfWeek>());
        }
        else
        {
            Assert.Equal(expected, reader.Current[1].ParseEnum<DayOfWeek>());
            Assert.Equal(expected, utf8Reader.Current[1].ParseEnum<DayOfWeek>());
        }
    }

    [Fact]
    public void ParseEnum_Flags()
    {
        using var reader = CsvReader.CreateFromString("x\n\"Read, Write\"\n1024");
        Assert.True(reader.Read());
        Assert.Equal(Permissions.Read | Permissions.Write, reader.Current[0].ParseEnum<Permissions>());
        Assert.True(reader.Read());
        Assert.Equal((Permissions)1024, reader.Current[0].ParseEnum<Permissions>());
    }

    [Fact]
    public void ParseErrorsDoNotContainLongValues()
    {
        foreach (var value in (string[])[new string('x', 100_000), new string('x', 99) + string.Concat(Enumerable.Repeat("😀", 50_000)), string.Concat(Enumerable.Repeat("é", 100_000))])
        {
            using var reader = CsvReader.CreateFromString("h\n" + value);
            using var utf8Reader = Utf8CsvReader.Create(Encoding.UTF8.GetBytes("h\n" + value));
            Assert.True(reader.Read());
            Assert.True(utf8Reader.Read());
            string[] messages =
            [
                Assert.Throws<CsvException>(() => reader.Current[0].Parse<int>()).Message,
                Assert.Throws<CsvException>(() => utf8Reader.Current[0].Parse<int>()).Message,
                Assert.Throws<CsvException>(() => utf8Reader.Current[0].ParseUtf16<int>()).Message,
            ];
            foreach (var message in messages)
            {
                Assert.Equal(messages[0], message);
                Assert.HasCountLessThan(300, message);
                Assert.Contains("…", message, StringComparison.Ordinal);
                Assert.DoesNotContain("\uFFFD", Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(message)), StringComparison.Ordinal);
            }

            Assert.HasCountLessThan(300, Assert.Throws<CsvException>(() => reader.Current[0].ParseEnum<DayOfWeek>()).Message);
            Assert.HasCountLessThan(300, Assert.Throws<CsvException>(() => utf8Reader.Current[0].ParseEnum<DayOfWeek>()).Message);
        }
    }

    [Theory]
    [InlineData("a\nb\"c\nd")]
    [InlineData("a\n\"b\"c\nd")]
    [InlineData("a\n\"b")]
    public void Strict_ErrorAfterValidRecords(string text)
    {
        // The records before the invalid one are returned first, and the error gives the position of the invalid record
        foreach (var vectorSize in (int[])[0, 16, 32, 64])
        {
            using var reader = CsvReader.CreateFromString(text, new CsvReaderOptions { HasHeaderRow = false, Strict = true, VectorSize = vectorSize });
            Assert.True(reader.Read());
            Assert.Equal("a", reader.Current[0].ToString());
            var exception = Assert.Throws<CsvException>(() => reader.Read());
            Assert.Equal(2, exception.LineNumber);
            Assert.Equal(1, exception.RowIndex);
            Assert.Equal(2, exception.Position);
        }
    }

    [Fact]
    public void BadDataHandler()
    {
        #region CsvReader_BadDataHandler
        var errors = new List<string>();
        var options = new CsvReaderOptions
        {
            BadDataHandler = context =>
            {
                errors.Add($"line {context.LineNumber}, column {context.ColumnName}: {context.Message}");
                return CsvBadDataAction.Skip; // or Accept to read the value as is, or Throw
            },
        };

        using var reader = CsvReader.CreateFromString("Name,Comment\nAlice,ok\nBob,\"quoted\" text\nCharlie,ok", options);
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.Current["Name"].ToString());
        }

        Assert.Equal(["Alice", "Charlie"], names);
        Assert.Equal(["line 3, column Comment: A quoted value is followed by characters that are not a separator."], errors);
        #endregion
    }

    public static TheoryData<string, string> BadDataCases() => new()
    {
        // Each error is "kind row line position column"
        { "a\nb\"c\nd", "QuoteInUnquotedValue 1 2 2 0" },
        { "a\n\"b\"c\nd", "CharactersAfterClosingQuote 1 2 2 0" },
        { "a\n\"b", "UnterminatedQuotedValue 1 2 2 0" },
        { "a\nx,\"y\"z,w\"v\nok", "CharactersAfterClosingQuote 1 2 2 1|QuoteInUnquotedValue 1 2 2 2" },
        { "\"a\nb\"c\n\"d\"\"e\"f", "CharactersAfterClosingQuote 0 1 0 0|CharactersAfterClosingQuote 1 3 7 0" },
        { "a\"b\n# c\"d\n\ne\"f\n", "QuoteInUnquotedValue 0 1 0 0|QuoteInUnquotedValue 2 4 11 0" },
        { "ok\n\"", "UnterminatedQuotedValue 1 2 3 0" },
        { "a,b\"\r\nc\r\n", "QuoteInUnquotedValue 0 1 0 1" },
    };

    [Theory]
    [MemberData(nameof(BadDataCases))]
    public void BadDataHandler_AllReaders(string text, string expectedErrors)
    {
        var baseOptions = new CsvReaderOptions { HasHeaderRow = false, CommentCharacter = '#' };
        foreach (var kind in Enum.GetValues<ReaderKind>())
        {
            foreach (var vectorSize in (int[])[0, 16, 32, 64])
            {
                var options = baseOptions with { VectorSize = vectorSize, BufferSize = kind is ReaderKind.Utf16TextReader or ReaderKind.Utf8Stream ? 2 : CsvReaderOptions.DefaultBufferSize };
                var nonStrict = ReadAll(text, kind, options);

                // Accept: the records are those of non-strict mode, and the handler is called for every error
                var errors = new List<CsvBadDataContext>();
                var accepted = ReadAll(text, kind, options with { BadDataHandler = context => { errors.Add(context); return CsvBadDataAction.Accept; } });
                Assert.Equal(Describe(nonStrict), Describe(accepted));
                Assert.Equal(expectedErrors, string.Join('|', errors.Select(DescribeError)));

                // Skip: the records are those of non-strict mode, without the records that have an error
                var skippedRows = errors.Select(e => e.RowIndex!.Value).ToHashSet();
                var skipErrors = new List<CsvBadDataContext>();
                var skipped = ReadAll(text, kind, options with { BadDataHandler = context => { skipErrors.Add(context); return CsvBadDataAction.Skip; } });
                Assert.Equal(Describe([.. nonStrict.Where((_, index) => !skippedRows.Contains(index))]), Describe(skipped));
                Assert.Equal(string.Join('|', errors.DistinctBy(e => e.RowIndex).Select(DescribeError)), string.Join('|', skipErrors.Select(DescribeError)));

                // Throw: the same exception as strict mode, even when strict mode is off
                var strictException = Assert.Throws<CsvException>(() => ReadAll(text, kind, options with { Strict = true }));
                var exception = Assert.Throws<CsvException>(() => ReadAll(text, kind, options with { BadDataHandler = _ => CsvBadDataAction.Throw }));
                Assert.Equal(strictException.Message, exception.Message);
                Assert.Equal(strictException.Position, exception.Position);
            }
        }

        static string DescribeError(CsvBadDataContext context) => string.Create(CultureInfo.InvariantCulture, $"{context.Kind} {context.RowIndex} {context.LineNumber} {context.Position} {context.ColumnIndex}");
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void BadDataHandler_ManyRecords(ReaderKind kind, int vectorSize)
    {
        // More records than a batch: the errors after the first record of a batch restart the scan from the invalid record
        var sb = new StringBuilder();
        for (var i = 0; i < 400; i++)
        {
            if (i % 7 == 3)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{i},x\"y\n");
            }
            else
            {
                sb.Append(CultureInfo.InvariantCulture, $"{i},\"v{i}\"\n");
            }
        }

        var text = sb.ToString();
        var errors = new List<long>();
        var options = new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize, BufferSize = 64 };
        var records = new List<(long LineNumber, string[] Values)>();
        var skipOptions = options with { BadDataHandler = context => { errors.Add(context.RowIndex!.Value); return CsvBadDataAction.Skip; } };
        ReadRecords(text, kind, skipOptions, (lineNumber, values) => records.Add((lineNumber, values)));

        var expectedErrors = Enumerable.Range(0, 400).Where(i => i % 7 == 3).Select(i => (long)i).ToList();
        Assert.Equal(expectedErrors, errors);
        Assert.HasCount(400 - expectedErrors.Count, records);
        foreach (var (lineNumber, values) in records)
        {
            Assert.Equal(lineNumber - 1, long.Parse(values[0], CultureInfo.InvariantCulture));
            Assert.Equal("v" + values[0], values[1]);
        }
    }

    [Fact]
    public void BadDataHandler_RowIndexCountsSkippedRecords()
    {
        var options = new CsvReaderOptions { BadDataHandler = _ => CsvBadDataAction.Skip };
        using var reader = CsvReader.CreateFromString("h\na\nb\"\nc", options);
        Assert.True(reader.Read());
        Assert.Equal(0, reader.RowIndex);
        Assert.True(reader.Read());
        Assert.Equal("c", reader.Current[0].ToString());
        Assert.Equal(2, reader.RowIndex);
        Assert.Equal(4, reader.LineNumber);
        Assert.False(reader.Read());
    }

    [Fact]
    public void BadDataHandler_HeaderRow()
    {
        var errors = new List<CsvBadDataContext>();
        var options = new CsvReaderOptions { BadDataHandler = context => { errors.Add(context); return CsvBadDataAction.Skip; } };
        using (var reader = CsvReader.CreateFromString("a\"b,c\nName\nAlice", options))
        {
            // The header row is skipped: the next row is the header row
            Assert.True(reader.Read());
            Assert.Equal("Name", reader.Header!.ColumnNames[0]);
            Assert.Equal("Alice", reader.Current["Name"].ToString());
            Assert.Equal(0, reader.RowIndex);
        }

        Assert.Null(Assert.Single(errors).RowIndex);
        Assert.Null(errors[0].ColumnName);

        // The errors of the records have the name of the column
        errors.Clear();
        using (var reader = CsvReader.CreateFromString("Name,Comment\nAlice,a\"b", options))
        {
            Assert.False(reader.Read());
        }

        Assert.Equal("Comment", Assert.Single(errors).ColumnName);
        Assert.Equal(1, errors[0].ColumnIndex);
        Assert.Equal(0, errors[0].RowIndex);
        Assert.Equal(CsvBadDataKind.QuoteInUnquotedValue, errors[0].Kind);
        Assert.Equal("Comment", errors[0].Exception.ColumnName);
        Assert.Equal(2, errors[0].Exception.LineNumber);
    }

    [Fact]
    public void BadDataHandler_ColumnCount()
    {
        var errors = new List<CsvBadDataContext>();
        foreach (var kind in Enum.GetValues<ReaderKind>())
        {
            errors.Clear();
            var options = new CsvReaderOptions { ValidateColumnCount = true, BadDataHandler = context => { errors.Add(context); return context.RowIndex == 1 ? CsvBadDataAction.Accept : CsvBadDataAction.Skip; } };
            var records = ReadAll("a,b\n1,2\n3\n4,5,6\n7,8", kind, options);
            Assert.Equal("[1|2]\n[3]\n[7|8]", Describe(records));
            Assert.Equal([1L, 2L], errors.Select(e => e.RowIndex!.Value));
            Assert.All(errors, e => Assert.Equal(CsvBadDataKind.ColumnCountMismatch, e.Kind));
            Assert.Equal([3L, 4L], errors.Select(e => e.LineNumber));
            Assert.Equal("The record has 1 columns, but 2 were expected.", errors[0].Message);
            Assert.Null(errors[0].ColumnIndex);
        }

        var exception = Assert.Throws<CsvException>(() => ReadAll("a\n1\n2,3", ReaderKind.Utf8Memory, new CsvReaderOptions { ValidateColumnCount = true, BadDataHandler = _ => CsvBadDataAction.Throw }));
        Assert.Equal(1, exception.RowIndex);
        Assert.Equal(3, exception.LineNumber);
    }

    [Fact]
    public void BadDataHandler_Invalid()
    {
        var options = new CsvReaderOptions { HasHeaderRow = false, BadDataHandler = _ => (CsvBadDataAction)42 };
        using var reader = CsvReader.CreateFromString("a\"b", options);
        Assert.Throws<InvalidOperationException>(() => reader.Read());

        // The exceptions of the handler end the reading
        using var reader2 = CsvReader.CreateFromString("a\"b", options with { BadDataHandler = _ => throw new FormatException() });
        Assert.Throws<FormatException>(() => reader2.Read());
    }

    [Fact]
    public void BadDataHandler_ValidDataIsNotReported()
    {
        // Valid data, including quotes at the edges of the buffer, is read the same with a handler
        var options = new CsvReaderOptions { HasHeaderRow = false, BufferSize = 1, BadDataHandler = _ => throw new InvalidOperationException("No error expected") };
        foreach (var kind in Enum.GetValues<ReaderKind>())
        {
            Assert.Equal("[a|b\"c|d]\n[e\\nf| g ]", Describe(ReadAll("a,\"b\"\"c\",d\r\n\"e\nf\",\" g \"", kind, options)));
        }
    }

    [Fact]
    public void MaxRowLength_ErrorAfterValidRecords()
    {
        var options = new CsvReaderOptions { HasHeaderRow = false, MaxRowLength = 10 };
        using var reader = CsvReader.Create(new StringReader("short\n" + new string('a', 11) + "\nb"), options);
        Assert.True(reader.Read());
        Assert.Equal("short", reader.Current[0].ToString());
        var exception = Assert.Throws<CsvException>(() => reader.Read());
        Assert.Equal(2, exception.LineNumber);
    }

    // With the large buffer, the invalid record is already in the buffer when the reader looks for it. With the small one, the reader needs more data.
    [Theory]
    [InlineData(4096, false)]
    [InlineData(4096, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public async Task ReadAsync_NoCurrentRecordAfterException(int bufferSize, bool completesAsynchronously)
    {
        var options = new CsvReaderOptions { HasHeaderRow = false, BufferSize = bufferSize, MaxRowLength = 10 };
        var data = Encoding.UTF8.GetBytes("short\n" + new string('a', 11) + "\nb");

        using var reader = CsvReader.Create(CreateStream(), options: options);
        Assert.True(await reader.ReadAsync());
        Assert.Equal("short", reader.Current[0].ToString());
        await Assert.ThrowsAsync<CsvException>(async () => await reader.ReadAsync());
        Assert.Throws<InvalidOperationException>(() => reader.Current.ToStringArray());

        using var utf8Reader = Utf8CsvReader.Create(CreateStream(), options);
        Assert.True(await utf8Reader.ReadAsync());
        Assert.Equal("short", utf8Reader.Current[0].ToString());
        await Assert.ThrowsAsync<CsvException>(async () => await utf8Reader.ReadAsync());
        Assert.Throws<InvalidOperationException>(() => utf8Reader.Current.ToStringArray());

        MemoryStream CreateStream() => completesAsynchronously ? new AsynchronousStream(data) : new MemoryStream(data);
    }

    [Fact]
    public void ManyRecords()
    {
        // More records than a batch, with comments and empty lines between them
        var sb = new StringBuilder();
        for (var i = 0; i < 1000; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{i},\"v{i}\"\n");
            if (i % 7 == 0)
            {
                sb.Append("# comment\n\n");
            }
        }

        foreach (var bufferSize in (int[])[1, 100, 16384])
        {
            using var reader = CsvReader.Create(new StringReader(sb.ToString()), new CsvReaderOptions { HasHeaderRow = false, CommentCharacter = '#', SkipEmptyLines = true, BufferSize = bufferSize });
            var count = 0;
            while (reader.Read())
            {
                Assert.Equal(count, reader.Current[0].Parse<int>());
                Assert.Equal("v" + count.ToString(CultureInfo.InvariantCulture), reader.Current[1].ToString());
                count++;
            }

            Assert.Equal(1000, count);
        }
    }

    [Fact]
    public void ValidateColumnCount()
    {
        var options = new CsvReaderOptions { ValidateColumnCount = true };
        using var reader = CsvReader.CreateFromString("a,b\n1,2\n3", options);
        Assert.True(reader.Read());
        var exception = Assert.Throws<CsvException>(() => reader.Read());
        Assert.Equal(3, exception.LineNumber);
        Assert.Equal(1, exception.RowIndex);
    }

    [Fact]
    public void MaxRowLength()
    {
        var options = new CsvReaderOptions { HasHeaderRow = false, BufferSize = 4, MaxRowLength = 10 };
        using var reader = CsvReader.Create(new StringReader("short\n\"" + new string('a', 100)), options);
        Assert.True(reader.Read());
        Assert.Throws<CsvException>(() => reader.Read());
    }

    [Fact]
    public void MaxRowLength_RowInBuffer()
    {
        var options = new CsvReaderOptions { HasHeaderRow = false, MaxRowLength = 10 };
        using var reader = CsvReader.Create(new StringReader(new string('a', 11) + "\nb"), options);
        Assert.Throws<CsvException>(() => reader.Read());
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void MaxRowLength_Boundary(ReaderKind kind, int vectorSize)
    {
        // The limit is the length of the record, without its line terminator and the byte order mark, wherever the reads end
        foreach (var maxRowLength in (int[])[1, 2, 10, 70])
        {
            foreach (var bufferSize in (int[])[1, 16, 1024])
            {
                foreach (var prefix in (string[])["", "\uFEFF"])
                {
                    foreach (var terminator in (string[])["", "\n", "\r", "\r\n"])
                    {
                        foreach (var next in (string[])["", "b"])
                        {
                            if (terminator.Length == 0 && next.Length > 0)
                                continue;

                            var options = new CsvReaderOptions { HasHeaderRow = false, MaxRowLength = maxRowLength, BufferSize = bufferSize, VectorSize = vectorSize };
                            var row = new string('a', maxRowLength);
                            string[][] expected = next.Length > 0 ? [[row], [next]] : [[row]];
                            Assert.Equal(expected, ReadAll(prefix + row + terminator + next, kind, options));
                            Assert.Equal(expected, ReadAll(prefix + row + terminator + next, kind, options with { Separator = null }));
                            if (kind is not (ReaderKind.Utf16Memory or ReaderKind.Utf8Memory))
                            {
                                Assert.Throws<CsvException>(() => ReadAll(prefix + row + "a" + terminator + next, kind, options));
                                Assert.Throws<CsvException>(() => ReadAll(prefix + row + "a" + terminator + next, kind, options with { Separator = null }));

                                // Short records after it: the line terminator of the record is in a full block
                                if (next.Length == 0)
                                {
                                    var records = string.Concat(Enumerable.Repeat("b\n", 100));
                                    Assert.Throws<CsvException>(() => ReadAll(prefix + row + "a" + terminator + records, kind, options));
                                }
                            }
                        }
                    }
                }

                // A carriage return in a quoted value is in the record
                if (kind is not (ReaderKind.Utf16Memory or ReaderKind.Utf8Memory))
                {
                    var options = new CsvReaderOptions { HasHeaderRow = false, MaxRowLength = maxRowLength, BufferSize = bufferSize, VectorSize = vectorSize };
                    Assert.Throws<CsvException>(() => ReadAll("\"" + new string('a', maxRowLength - 1) + "\r\n\"", kind, options));
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void MaxRowLength_Comments(ReaderKind kind, int vectorSize)
    {
        // The comments are not in the records, and are not kept in the buffer: they can be longer than the maximum length of a record
        foreach (var separator in (char?[])[',', null])
        {
            foreach (var bufferSize in (int[])[1, 16, 64])
            {
                foreach (var terminator in (string[])["\n", "\r", "\r\n"])
                {
                    var options = new CsvReaderOptions { HasHeaderRow = false, CommentCharacter = '#', Separator = separator, MaxRowLength = 10, BufferSize = bufferSize, VectorSize = vectorSize };
                    var comment = "#" + new string('x', 500) + terminator;
                    Assert.Equal([["a", "b"], ["c", "d"]], ReadAll(comment + "a,b" + terminator + comment + comment + "c,d" + terminator + comment, kind, options));
                    Assert.Equal([["a", "b"], ["c", "d"]], ReadAll(comment + "a,b" + terminator + "c,d" + terminator + comment[..200], kind, options));

                    // The line numbers
                    var lines = new List<long>();
                    ReadRecords(comment + "a,b" + terminator + comment + comment + "c,d", kind, options, (lineNumber, _) => lines.Add(lineNumber));
                    Assert.Equal([2L, 5L], lines);
                }
            }
        }
    }

    [Fact]
    public void MaxColumnCount()
    {
        #region CsvReader_MaxColumnCount
        var options = new CsvReaderOptions { HasHeaderRow = false, MaxColumnCount = 3 };
        using var reader = CsvReader.CreateFromString("a,b,c\nd,e,f,g", options);

        Assert.True(reader.Read());
        Assert.Throws<CsvException>(() => reader.Read());
        #endregion
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void MaxColumnCount_Boundary(ReaderKind kind, int vectorSize)
    {
        foreach (var maxColumnCount in (int[])[1, 2, 15, 16, 17, 64, 100])
        {
            foreach (var bufferSize in (int[])[1, 64, 4096])
            {
                var options = new CsvReaderOptions { HasHeaderRow = false, MaxColumnCount = maxColumnCount, BufferSize = bufferSize, VectorSize = vectorSize };
                foreach (var value in (string[])["", "a", "\"a\"", "\"a\nb\""])
                {
                    foreach (var before in (int[])[0, 1, 40])
                    {
                        foreach (var after in (string[])["", "\n", "\nb\n"])
                        {
                            var valid = string.Join(',', Enumerable.Repeat("b", maxColumnCount));
                            var prefix = string.Concat(Enumerable.Repeat(valid + "\n", before));
                            var row = string.Join(',', Enumerable.Repeat(value.Length is 0 && maxColumnCount is 1 ? "b" : value, maxColumnCount));
                            Assert.HasCount(before + (after.Length > 1 ? 2 : 1), ReadAll(prefix + row + after, kind, options));

                            // The records before are read first
                            var count = 0;
                            var exception = Assert.Throws<CsvException>(() => ReadRecords(prefix + row + ",x" + after, kind, options, (_, _) => count++));
                            Assert.Equal(before, count);
                            Assert.Equal(before + 1, exception.LineNumber);
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void Limits_ReadAgain()
    {
        // A record over a limit ends the reading: the next calls throw the same exception, whatever the part of the record that is in the buffer
        foreach (var record in (string[])["a,b,c,d", "aaaaaaaaaaaaaaaaaaaaaaaaaa", "aaaaaaaaaa,,,,,,,,,,,,,,,,,,,,", "\"aaaaaaaaaa\nb\",,,,,,,,,,,,,,,,,,,"])
        {
            for (var bufferSize = 1; bufferSize < 40; bufferSize++)
            {
                var options = new CsvReaderOptions { HasHeaderRow = false, MaxColumnCount = 3, MaxRowLength = 20, BufferSize = bufferSize };
                using var reader = CsvReader.Create(new StringReader("x\n" + record + "\ny"), options);
                Check(reader.Read);

                using var utf8Reader = Utf8CsvReader.Create(new MemoryStream(Encoding.UTF8.GetBytes("x\n" + record + "\ny")), options);
                Check(utf8Reader.Read);
            }
        }

        static void Check(Func<bool> read)
        {
            Assert.True(read());
            var exception = Assert.Throws<CsvException>(() => read());
            Assert.Equal(2, exception.LineNumber);
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(exception.Message, Assert.Throws<CsvException>(() => read()).Message);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MaxColumnCount_Invalid(int maxColumnCount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CsvReader.CreateFromString("", new CsvReaderOptions { MaxColumnCount = maxColumnCount }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Utf8CsvReader.Create(ReadOnlyMemory<byte>.Empty, new CsvReaderOptions { MaxColumnCount = maxColumnCount }));
    }

    [Theory]
    [InlineData(',', '"', ',')]
    [InlineData(',', '"', '"')]
    [InlineData(';', '\'', ';')]
    [InlineData(null, '"', '"')]
    public void CommentCharacter_Invalid(char? separator, char quote, char comment)
    {
        var options = new CsvReaderOptions { Separator = separator, Quote = quote, CommentCharacter = comment };
        Assert.Throws<ArgumentException>(() => CsvReader.CreateFromString("", options));
        Assert.Throws<ArgumentException>(() => Utf8CsvReader.Create(ReadOnlyMemory<byte>.Empty, options));
    }

    [Theory]
    [InlineData(',', "a;b,,,", ';')]
    [InlineData(',', "a", ';')]
    [InlineData(';', "a;;;,b", ',')]
    [InlineData('|', "a||,b", ',')]
    public void DetectSeparator_CommentCharacterIsCandidate(char comment, string text, char expected)
    {
        // The comment character is never the separator, which could not be read
        var options = new CsvReaderOptions { HasHeaderRow = false, Separator = null, CommentCharacter = comment };
        foreach (var kind in Enum.GetValues<ReaderKind>())
        {
            Assert.Equal(expected, ReadWithSeparator(text, kind, options).Separator);
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void ManyEmptyLines(ReaderKind kind, int vectorSize)
    {
        // The skipped empty lines do not use memory for columns
        var options = new CsvReaderOptions { HasHeaderRow = false, SkipEmptyLines = true, VectorSize = vectorSize, BufferSize = 256 };
        var lines = new string('\n', 100_000);
        Assert.Equal([["a", "b"], ["c"], ["d", "", "e"]], ReadAll(lines + "a,b" + lines + "c\n" + lines + "d,,e" + lines, kind, options));
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void DetectSeparator_FirstRecord(ReaderKind kind, int vectorSize)
    {
        var comments = new CsvReaderOptions { HasHeaderRow = false, CommentCharacter = '#' };
        var all = comments with { SkipEmptyLines = true };
        foreach (var bufferSize in (int[])[1, 16, 1024])
        {
            foreach (var terminator in (string[])["\n", "\r", "\r\n"])
            {
                foreach (var (text, separator, lineNumber, options) in ((string, char, long, CsvReaderOptions)[])
                [
                    ("a;b", ';', 1, all),
                    ("a\tb", '\t', 1, all),
                    ("a|b", '|', 1, all),
                    ("a", ',', 1, all),
                    ("# x,y,z\na;b", ';', 2, comments),
                    ("#\n#,\na;b\nc,d,e,f", ';', 3, comments),
                    ("\n\n# x,y,z\n\na;b", ';', 5, all),
                    ("\na;b", ',', 1, comments),
                    ("# only,a,comment", ',', 0, all),
                    ("\n\n", ',', 0, all),
                    ("\"a,\n,,\n\";b\nc,d,e,f", ';', 1, all),
                    ("\"a\"\",,,\";b", ';', 1, all),
                    ("a\",b;c;d", ';', 1, all),
                    ("Name\"x;Age\nAlice\"x;30", ';', 1, all),
                    ("a\"\"x;b,c;d", ';', 1, all),
                    ("a; \",,,,\"", ';', 1, all with { Trim = CsvTrimOptions.Outer }),
                    ("a; \",,,\"", ',', 1, all),
                    ("a;\"b", ';', 1, all),
                    ("a;b;'c,d,e'", ';', 1, all with { Quote = '\'' }),
                    (",hello,", ';', 1, all with { Quote = ',' }),
                    (",a,", ';', 1, all with { Quote = ',' }),
                    (",a|b|b,\t,c,", '\t', 1, all with { Quote = ',' }),
                    ("a;\"b|\"", ';', 1, all with { Quote = null }),
                    ("", ';', 0, all with { Quote = ',' }),
                ])
                {
                    var data = text.Replace("\n", terminator, StringComparison.Ordinal);
                    foreach (var prefix in (string[])["", "\uFEFF"])
                    {
                        var detect = options with { Separator = null, BufferSize = bufferSize, VectorSize = vectorSize };
                        var (actualSeparator, actual) = ReadWithSeparator(prefix + data, kind, detect);
                        Assert.Equal(separator, actualSeparator, $"Input: {data}");
                        Assert.Equal(lineNumber, actual.Count == 0 ? 0 : actual[0].LineNumber);

                        // The records and the line numbers are the ones the detected separator gives
                        var (_, expected) = ReadWithSeparator(prefix + data, kind, detect with { Separator = separator });
                        Assert.Equal(expected, actual);
                    }
                }
            }
        }
    }

    private static (char Separator, List<(long LineNumber, string Values)> Records) ReadWithSeparator(string text, ReaderKind kind, CsvReaderOptions options)
    {
        var records = new List<(long LineNumber, string Values)>();
        var bytes = Encoding.UTF8.GetBytes(text);
        if (kind is ReaderKind.Utf16Memory or ReaderKind.Utf16TextReader or ReaderKind.Utf16ChunkedTextReader)
        {
            using var reader = kind is ReaderKind.Utf16Memory
                ? CsvReader.CreateFromString(text, options)
                : CsvReader.Create(kind is ReaderKind.Utf16TextReader ? new StringReader(text) : new ChunkedTextReader(text), options);
            while (reader.Read())
            {
                records.Add((reader.LineNumber, Describe([reader.Current.ToStringArray()])));
            }

            return (reader.Separator, records);
        }

        using var utf8Reader = kind is ReaderKind.Utf8Memory
            ? Utf8CsvReader.Create(bytes, options)
            : Utf8CsvReader.Create(kind is ReaderKind.Utf8Stream ? new MemoryStream(bytes) : new ChunkedStream(bytes), options);
        while (utf8Reader.Read())
        {
            records.Add((utf8Reader.LineNumber, Describe([utf8Reader.Current.ToStringArray()])));
        }

        return (utf8Reader.Separator, records);
    }

    [Fact]
    public void DetectSeparator_CommentsBeforeHeader()
    {
        var options = new CsvReaderOptions { Separator = null, CommentCharacter = '#' };
        using var reader = CsvReader.CreateFromString("# metadata\nName;Age\nAlice;30", options);
        Assert.True(reader.Read());
        Assert.Equal(';', reader.Separator);
        Assert.Equal(["Name", "Age"], reader.Header!.ColumnNames);
        Assert.Equal(["Alice", "30"], reader.Current.ToStringArray());
        Assert.Equal(3, reader.LineNumber);
    }

    [Fact]
    public void DetectSeparator_LongRecord()
    {
        // Only the start of the record is searched, whatever the size of the reads
        var text = new string('a', 64 * 1024) + ";b\n";
        var options = new CsvReaderOptions { Separator = null, HasHeaderRow = false };
        foreach (var kind in Enum.GetValues<ReaderKind>())
        {
            Assert.Equal(',', ReadWithSeparator(text, kind, options).Separator);
            Assert.Equal(';', ReadWithSeparator(text[1..], kind, options).Separator);
        }

        // The comments are not in the record: they do not count in the limits
        var comments = string.Concat(Enumerable.Repeat("# " + new string(',', 60) + "\r\n", 5_000));
        foreach (var kind in Enum.GetValues<ReaderKind>())
        {
            var (separator, records) = ReadWithSeparator(comments + "a;b", kind, options with { CommentCharacter = '#', MaxRowLength = 100 });
            Assert.Equal(';', separator);
            Assert.Equal([(5_001L, "[a|b]")], records);
        }
    }

    [Fact]
    public void ByteOrderMark()
    {
        using var reader = Utf8CsvReader.Create((byte[])[0xEF, 0xBB, 0xBF, .. "A\n1"u8]);
        Assert.True(reader.Read());
        Assert.Equal(["A"], reader.Header!.ColumnNames);

        using var utf16Reader = CsvReader.CreateFromString("\uFEFFA\n1");
        Assert.True(utf16Reader.Read());
        Assert.Equal(["A"], utf16Reader.Header!.ColumnNames);
    }

    [Fact]
    public void StreamEncoding()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Name\nÉlise")).ToArray();
        using var reader = CsvReader.Create(new MemoryStream(bytes));
        Assert.True(reader.Read());
        Assert.Equal("Élise", reader.Current["Name"].ToString());
    }

    [Fact]
    public async Task StreamWithSeveralByteOrderMarks()
    {
        // Only the first U+FEFF is a byte order mark: the next one is data
        var options = new CsvReaderOptions { HasHeaderRow = false };
        Encoding?[] encodings =
        [
            null,
            Encoding.UTF8,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Encoding.Unicode,
            new UnicodeEncoding(bigEndian: false, byteOrderMark: false),
            Encoding.BigEndianUnicode,
            new UnicodeEncoding(bigEndian: true, byteOrderMark: false),
            Encoding.UTF32,
            new UTF32Encoding(bigEndian: true, byteOrderMark: false),
        ];

        foreach (var encoding in encodings)
        {
            for (var count = 0; count <= 3; count++)
            {
                var bytes = (encoding ?? Encoding.UTF8).GetBytes(new string('\uFEFF', count) + "a,b\nc,d");
                string[] expected = [new string('\uFEFF', Math.Max(count - 1, 0)) + "a", "b"];

                using var reader = CsvReader.Create(new MemoryStream(bytes), encoding, options);
                Assert.True(reader.Read());
                Assert.Equal(expected, reader.Current.ToStringArray());

                using var asyncReader = CsvReader.Create(new MemoryStream(bytes), encoding, options);
                Assert.True(await asyncReader.ReadAsync());
                Assert.Equal(expected, asyncReader.Current.ToStringArray());

                if (encoding is null or UTF8Encoding)
                {
                    using var utf8Reader = Utf8CsvReader.Create(new MemoryStream(bytes), options);
                    Assert.True(utf8Reader.Read());
                    Assert.Equal(expected, utf8Reader.Current.ToStringArray());
                }
            }
        }

        // The byte order mark of the data selects the encoding, whatever the encoding of the caller
        using var detectedReader = CsvReader.Create(new MemoryStream(Encoding.Unicode.GetBytes("\uFEFF\uFEFFA\n1")), Encoding.UTF8);
        Assert.True(detectedReader.Read());
        Assert.Equal(["\uFEFFA"], detectedReader.Header!.ColumnNames);
    }

    [Fact]
    public void StreamByteOrderMark_EncodingWithoutDetection()
    {
        // StreamReader does not remove the byte order mark of the encodings it does not detect
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!;
        using var reader = CsvReader.Create(new MemoryStream(encoding.GetBytes("\uFEFFA\n1")), encoding);
        Assert.True(reader.Read());
        Assert.Equal(["A"], reader.Header!.ColumnNames);
    }

    [Fact]
    public async Task StreamByteOrderMarkAfterShortFirstRead()
    {
        // StreamReader looks for a byte order mark in the next read when the first read returns fewer bytes than a byte order mark: the reader must not
        // remove a U+FEFF from the middle of the data, nor detect another encoding from it
        var options = new CsvReaderOptions { HasHeaderRow = false };
        foreach (var encoding in (Encoding[])[Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32])
        {
            var bytesWithPreamble = encoding.GetPreamble().Concat(encoding.GetBytes("a,b")).ToArray();
            for (var firstReadLength = 1; firstReadLength <= 3; firstReadLength++)
            {
                var bytes = encoding.GetBytes(new string('n', firstReadLength) + "\uFEFF,\uFEFF");
                var expected = encoding.GetString(bytes).Split(',');
                using (var reader = CsvReader.Create(new ShortFirstReadStream(bytes, firstReadLength), encoding, options))
                {
                    Assert.True(reader.Read());
                    Assert.Equal(expected, reader.Current.ToStringArray());
                }

                await using (var reader = CsvReader.Create(new ShortFirstReadStream(bytes, firstReadLength), encoding, options))
                {
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal(expected, reader.Current.ToStringArray());
                }

                using (var reader = CsvReader.Create(new ShortFirstReadStream(bytesWithPreamble, firstReadLength), encoding, options))
                {
                    Assert.True(reader.Read());
                    Assert.Equal(["a", "b"], reader.Current.ToStringArray());
                }
            }
        }
    }

    [Fact]
    public void InvalidUtf8IsReplaced()
    {
        using var reader = Utf8CsvReader.Create((byte[])[(byte)'a', 0xFF, (byte)'b'], new CsvReaderOptions { HasHeaderRow = false });
        Assert.True(reader.Read());
        Assert.Equal("a\uFFFDb", reader.Current[0].ToString());
    }

    [Fact]
    public void Utf8ValuesAreDecodedAsUtf8()
    {
        // ASCII values have a faster path: values of every length up to a few vectors, ASCII, or with a non-ASCII character or an invalid byte at
        // each position, decode as Encoding.UTF8 does
        var options = new CsvReaderOptions { HasHeaderRow = false };
        for (var length = 0; length <= 70; length++)
        {
            var ascii = Enumerable.Range(0, length).Select(i => (byte)('a' + (i % 26))).ToArray();
            List<byte[]> values = [ascii];
            for (var position = 0; position < length; position++)
            {
                values.Add([.. ascii[..position], 0xFF, .. ascii[(position + 1)..]]);
                values.Add([.. ascii[..position], .. "\u00E9"u8, .. ascii[(position + 1)..]]);
                values.Add([.. ascii[..position], .. "\u65E5"u8, .. ascii[(position + 1)..]]);
            }

            foreach (var value in values)
            {
                byte[] data = [.. "x,"u8, .. value];
                using var reader = Utf8CsvReader.Create(data, options);
                Assert.True(reader.Read());
                Assert.Equal(Encoding.UTF8.GetString(value), reader.Current[1].ToString());
                Assert.Equal(Encoding.UTF8.GetString(data), reader.Current.ToString());
                Assert.Equal(Encoding.UTF8.GetString(value), Assert.Single(CsvSerializer.Deserialize<Person>((byte[])[.. "Name,Age\n"u8, .. value, .. ",1\n"u8])).Name);
            }
        }
    }

    [Fact]
    public void Utf8ValuesOfLongRecordsAreDecodedAsUtf8()
    {
        // Values of many lengths in long records, read in any order and read again, with values that are quoted, escaped, not ASCII or not valid
        // UTF-8, decode as Encoding.UTF8 does
        string[] specials = ["\"q\"", "\"a,\"\"b\"", "été", "日", ""];
        for (var length = 1; length < 300; length += 7)
        {
            var values = new List<byte[]>();
            for (var i = 0; i < 40; i++)
            {
                var value = i % 9 == 4 ? specials[i % specials.Length] : new string((char)('a' + (i % 26)), (length * (i + 1)) % 301);
                values.Add(i % 13 == 7 ? [.. Encoding.UTF8.GetBytes(value), 0xFF] : Encoding.UTF8.GetBytes(value));
            }

            var data = values.SelectMany((value, i) => i == 0 ? value : [(byte)',', .. value]).ToArray();
            var expected = ReadAll(Encoding.UTF8.GetString(data), ReaderKind.Utf16Memory, new CsvReaderOptions { HasHeaderRow = false }).Single();
            foreach (var order in (int[][])[[.. Enumerable.Range(0, 40)], [.. Enumerable.Range(0, 40).Reverse()], [.. Enumerable.Range(0, 40).Select(i => (i * 17) % 40)]])
            {
                using var reader = Utf8CsvReader.Create(data, new CsvReaderOptions { HasHeaderRow = false });
                Assert.True(reader.Read());
                foreach (var column in order)
                {
                    Assert.Equal(expected[column], reader.Current[column].ToString());
                }

                // A value read again gives the same string
                Assert.Equal(expected[order[0]], reader.Current[order[0]].ToString());
            }
        }
    }

    [Fact]
    public void PoolStrings()
    {
        var options = new CsvReaderOptions { HasHeaderRow = false, PoolStrings = true };
        using var reader = CsvReader.CreateFromString("abc\nabc", options);
        Assert.True(reader.Read());
        var first = reader.Current[0].ToString();
        Assert.True(reader.Read());
        Assert.Same(first, reader.Current[0].ToString());
    }

    [Fact]
    public void PoolStrings_LongValues()
    {
        #region CsvReader_PoolStrings
        // The paths are longer than the default limit of 32 characters
        var options = new CsvReaderOptions { PoolStrings = true, MaxPooledStringLength = 100 };
        using var reader = CsvReader.CreateFromString("Path\n/usr/share/dotnet/sdk/11.0.100/Sdks\n/usr/share/dotnet/sdk/11.0.100/Sdks", options);
        var paths = new List<string>();
        while (reader.Read())
        {
            paths.Add(reader.Current["Path"].ToString());
        }

        Assert.Same(paths[0], paths[1]);
        #endregion
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(1024)]
    public void PoolStrings_MaxPooledStringLength(int maxLength)
    {
        // The values up to the maximum length are reused, from the last value of their column or from another column, and the longer ones are not
        var pooled = new string('a', maxLength);
        var other = new string('é', maxLength);
        var notPooled = new string('b', maxLength + 1);
        var text = $"{pooled},{notPooled},{other}\n{pooled},{notPooled},{pooled}\n";
        var options = new CsvReaderOptions { HasHeaderRow = false, PoolStrings = true, MaxPooledStringLength = maxLength };

        using (var reader = CsvReader.CreateFromString(text, options))
        {
            AssertPooled([.. ReadAll(reader)]);
        }

        using (var reader = Utf8CsvReader.Create(Encoding.UTF8.GetBytes(text), options))
        {
            var records = new List<string[]>();
            while (reader.Read())
            {
                records.Add(reader.Current.ToStringArray());
            }

            AssertPooled(records);
        }

        void AssertPooled(List<string[]> records)
        {
            Assert.Equal([pooled, notPooled, other], records[0]);
            Assert.Equal([pooled, notPooled, pooled], records[1]);
            Assert.Same(records[0][0], records[1][0]);
            Assert.Same(records[0][0], records[1][2]);
            Assert.NotSame(records[0][1], records[1][1]);
        }

        static IEnumerable<string[]> ReadAll(CsvReader reader)
        {
            while (reader.Read())
            {
                yield return reader.Current.ToStringArray();
            }
        }
    }

    [Fact]
    public void PoolStrings_ManyDistinctValues()
    {
        // The pool stops growing after a few thousand strings: the next values are new strings with the right text
        var values = Enumerable.Range(0, 10_000).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var text = string.Join('\n', values) + "\n" + string.Join('\n', values);
        using var reader = CsvReader.CreateFromString(text, new CsvReaderOptions { HasHeaderRow = false, PoolStrings = true });
        var index = 0;
        while (reader.Read())
        {
            Assert.Equal(values[index % values.Length], reader.Current[0].ToString());
            index++;
        }

        Assert.Equal(values.Length * 2, index);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1025)]
    public void PoolStrings_InvalidMaxPooledStringLength(int maxLength)
    {
        var options = new CsvReaderOptions { PoolStrings = true, MaxPooledStringLength = maxLength };
        Assert.Throws<ArgumentOutOfRangeException>(() => CsvReader.CreateFromString("a", options));
        Assert.Throws<ArgumentOutOfRangeException>(() => Utf8CsvReader.Create("a"u8.ToArray(), options));
    }

    [Fact]
    public void CurrentWithoutRead()
    {
        using var reader = CsvReader.CreateFromString("a");
        Assert.Throws<InvalidOperationException>(() => _ = reader.Current);
    }

    [Fact]
    public void ReadByNameWithoutHeader()
    {
        using var reader = CsvReader.CreateFromString("a", new CsvReaderOptions { HasHeaderRow = false });
        Assert.True(reader.Read());
        Assert.Throws<InvalidOperationException>(() => { _ = reader.Current["a"]; });
    }

    [Fact]
    public void ReadUnknownColumn()
    {
        using var reader = CsvReader.CreateFromString("a\n1");
        Assert.True(reader.Read());
        Assert.Throws<KeyNotFoundException>(() => { _ = reader.Current["b"]; });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = reader.Current[1]; });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(64)]
    public void StrictError_AfterColumnsGrow_ReturnsPooledArraysOnce(int vectorSize)
    {
        // The record has more columns than the first array of column ends: the error is thrown after the array is replaced by a larger one
        var text = string.Join(',', Enumerable.Range(0, 1000)) + ",a\"b\n";
        using (var reader = CsvReader.CreateFromString(text, new CsvReaderOptions { HasHeaderRow = false, Strict = true, VectorSize = vectorSize }))
        {
            Assert.Throws<CsvException>(() => reader.Read());
        }

        // An array returned twice to the pool is rented twice
        var rented = new int[64][];
        for (var i = 0; i < rented.Length; i++)
        {
            rented[i] = System.Buffers.ArrayPool<int>.Shared.Rent(256);
        }

        try
        {
            Assert.HasCount(rented.Length, rented.Distinct(ReferenceEqualityComparer.Instance));
        }
        finally
        {
            foreach (var array in rented)
            {
                System.Buffers.ArrayPool<int>.Shared.Return(array);
            }
        }
    }

    [Fact]
    public void DuplicateColumnNames()
    {
        using var reader = CsvReader.CreateFromString("a,a\n1,2");
        Assert.True(reader.Read());
        Assert.Equal("1", reader.Current["a"].ToString());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(100)]
    public void HeaderLookup(int columnCount)
    {
        // Small headers are searched linearly, large ones with a dictionary: both find the first column with a name, with the comparer
        var names = Enumerable.Range(0, columnCount).Select(i => "c" + (i % (columnCount - 1)).ToString(CultureInfo.InvariantCulture)).ToArray();
        var text = string.Join(',', names) + "\n" + string.Join(',', Enumerable.Range(0, columnCount));
        using var reader = CsvReader.CreateFromString(text, new CsvReaderOptions { ColumnNameComparer = StringComparer.OrdinalIgnoreCase });
        Assert.True(reader.Read());
        for (var i = 0; i < columnCount - 1; i++)
        {
            var name = "C" + i.ToString(CultureInfo.InvariantCulture);
            Assert.Equal(i, reader.Header!.IndexOf(name));
            Assert.Equal(i.ToString(CultureInfo.InvariantCulture), reader.Current[name].ToString());
        }

        Assert.Equal(-1, reader.Header!.IndexOf("missing"));
        Assert.False(reader.Header.TryGetIndex("missing", out _));
        Assert.False(reader.Current.TryGetField("missing", out _));

        // The names found are kept by reference: the same instances read in any order, other instances of the same names, and the names of the
        // header, find the same columns. The name of the last column is also the name of the first one, which it finds.
        var instances = Enumerable.Range(0, columnCount - 1).Select(i => "C" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        string[][] orders = [instances, [.. instances.Reverse()], [.. instances.Where((_, i) => i % 2 == 0), .. instances.Where((_, i) => i % 2 == 1)]];
        for (var round = 0; round < 3; round++)
        {
            foreach (var order in orders)
            {
                foreach (var name in order)
                {
                    var expected = int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture);
                    Assert.Equal(expected, reader.Header.IndexOf(name));
                    Assert.Equal(expected, reader.Header.IndexOf(new string(name.AsSpan())));
                    Assert.Equal(expected, reader.Header.IndexOf(names[expected]));
                }

                Assert.Equal(0, reader.Header.IndexOf(names[^1]));
                Assert.Equal(-1, reader.Header.IndexOf("missing"));
            }
        }
    }

    [Fact]
    public void ColumnNameComparer()
    {
        using var reader = CsvReader.CreateFromString("Name\nAlice", new CsvReaderOptions { ColumnNameComparer = StringComparer.OrdinalIgnoreCase });
        Assert.True(reader.Read());
        Assert.Equal("Alice", reader.Current["NAME"].ToString());
    }

    [Theory]
    [InlineData('\n')]
    [InlineData('\r')]
    public void InvalidSeparator(char separator)
    {
        Assert.Throws<ArgumentException>(() => CsvReader.CreateFromString("a", new CsvReaderOptions { Separator = separator }));
    }

    [Fact]
    public void Utf8RequiresAsciiSeparator()
    {
        Assert.Throws<ArgumentException>(() => Utf8CsvReader.Create(Array.Empty<byte>(), new CsvReaderOptions { Separator = '§' }));
    }

    [Fact]
    public void NonAsciiSeparator()
    {
        using var reader = CsvReader.CreateFromString("a•b\u012Cc•\"d•e\"", new CsvReaderOptions { HasHeaderRow = false, Separator = '•' });
        Assert.True(reader.Read());
        Assert.Equal(["a", "b\u012Cc", "d•e"], reader.Current.ToStringArray());
    }

    [Fact]
    public async Task ReadAsync_Cancellation()
    {
        using var reader = CsvReader.Create(new StringReader("a\n1"));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.ReadAsync(cts.Token));
    }

    [Fact]
    public void Dispose_LeaveOpen()
    {
        var stream = new MemoryStream("a\n1"u8.ToArray());
        using (var reader = Utf8CsvReader.Create(stream, leaveOpen: true))
        {
            Assert.True(reader.Read());
        }

        Assert.True(stream.CanRead);
        using (Utf8CsvReader.Create(stream))
        {
        }

        Assert.False(stream.CanRead);
    }

    [Fact]
    public void ReadAfterDispose()
    {
        var reader = CsvReader.CreateFromString("a\n1");
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reader.Read());
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void Scenarios(ReaderKind kind, int vectorSize)
    {
        foreach (var (input, expected) in GetScenarios())
        {
            var actual = ReadAll(input, kind, new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize, BufferSize = 7 });
            Assert.Equal(Describe(expected), Describe(actual), $"Input: {input.ReplaceLineEndings("\\n")}");
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void AllPositions(ReaderKind kind, int vectorSize)
    {
        // A special character at every position around the 16, 32 and 64 element blocks
        string[] specials = [",", "\"", "\r\n", "\n", "\r", "\"\"", "é", "\u012C", "\u7FFF", "\u8000", "\uFF0C", "\uFFFF"];
        foreach (var special in specials)
        {
            for (var length = 1; length < 140; length++)
            {
                for (var position = 0; position < length; position += 1 + (length / 20))
                {
                    var sb = new StringBuilder();
                    for (var i = 0; i < length; i++)
                    {
                        sb.Append(i == position ? special : ((char)('a' + (i % 26))).ToString());
                    }

                    sb.Append(",x\"y\",\"z\"\"w\"\n\"q");
                    var text = sb.ToString();
                    var expected = ReferenceParser.Parse(text, ',', '"');
                    var actual = ReadAll(text, kind, new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize, BufferSize = 1 + (length % 13) });
                    Assert.Equal(Describe(expected), Describe(actual), $"Input: {text.ReplaceLineEndings("\\n")}");
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void DenseSeparators(ReaderKind kind, int vectorSize)
    {
        // Blocks with up to 64 separators, before and after line terminators, and after a block of empty lines: the separators before a line
        // terminator can be stored at once
        var options = new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize };
        for (var count = 0; count < 140; count++)
        {
            var sb = new StringBuilder();
            for (var row = 0; row < 4; row++)
            {
                for (var i = 0; i < count; i++)
                {
                    sb.Append('a', (i + row) % 3).Append(',');
                }

                sb.Append(row switch { 0 => "\n", 1 => "\r\n", 2 => "\n\n\n", _ => "\r\n,\n" });
            }

            sb.Append('\n', count % 66).Append(',', count);
            var text = sb.ToString();
            var expected = ReferenceParser.Parse(text, ',', '"');
            var actual = ReadAll(text, kind, options);
            Assert.Equal(Describe(expected), Describe(actual), $"Input: {text.ReplaceLineEndings("\\n")}");
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void FieldProperties(ReaderKind kind, int vectorSize)
    {
        // The raw text of a field is found again from the record being read: the records span the blocks and the buffers
        string[] raw = ["a", "\"b,c\"", "\"d\"\"e\"", "  ", "\"\"", "123.5", ""];
        string[] values = ["a", "b,c", "d\"e", "  ", "", "123.5", ""];
        const int RecordCount = 200;
        var options = new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize };
        var text = string.Concat(Enumerable.Repeat(string.Join(',', raw) + "\r\n", RecordCount));
        var count = 0;
        if (kind is ReaderKind.Utf16Memory or ReaderKind.Utf16TextReader or ReaderKind.Utf16ChunkedTextReader)
        {
            using var reader = kind switch
            {
                ReaderKind.Utf16Memory => CsvReader.CreateFromString(text, options),
                ReaderKind.Utf16TextReader => CsvReader.Create(new StringReader(text), options),
                _ => CsvReader.Create(new ChunkedTextReader(text), options),
            };

            while (reader.Read())
            {
                var record = reader.Current;
                Assert.Equal(raw.Length, record.ColumnCount);
                for (var i = 0; i < raw.Length; i++)
                {
                    var field = record[i];
                    Assert.Equal(i, field.ColumnIndex);
                    Assert.Equal(raw[i].StartsWith('"', StringComparison.Ordinal), field.IsQuoted);
                    Assert.Equal(raw[i], field.RawSpan.ToString());
                    Assert.Equal(values[i], field.ToString());
                }

                count++;
            }
        }
        else
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            using var reader = kind switch
            {
                ReaderKind.Utf8Memory => Utf8CsvReader.Create(bytes, options),
                ReaderKind.Utf8Stream => Utf8CsvReader.Create(new MemoryStream(bytes), options),
                _ => Utf8CsvReader.Create(new ChunkedStream(bytes), options),
            };

            while (reader.Read())
            {
                var record = reader.Current;
                Assert.Equal(raw.Length, record.ColumnCount);
                for (var i = 0; i < raw.Length; i++)
                {
                    var field = record[i];
                    Assert.Equal(i, field.ColumnIndex);
                    Assert.Equal(raw[i].StartsWith('"', StringComparison.Ordinal), field.IsQuoted);
                    Assert.Equal(raw[i], Encoding.UTF8.GetString(field.RawUtf8Span));
                    Assert.Equal(values[i], field.ToString());
                }

                count++;
            }
        }

        Assert.Equal(RecordCount, count);
        Assert.True(default(CsvField).RawSpan.IsEmpty);
        Assert.False(default(CsvField).IsQuoted);
        Assert.Equal(0, default(Utf8CsvField).ColumnIndex);
        Assert.True(default(Utf8CsvField).RawUtf8Span.IsEmpty);
        Assert.True(default(CsvRecord).RawSpan.IsEmpty);
        Assert.True(default(Utf8CsvRecord).RawUtf8Span.IsEmpty);
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void QuotedValuesFollowedBySeparators(ReaderKind kind, int vectorSize)
    {
        // Quoted values that close anywhere in a SIMD block, followed by separators in the same block and the next ones: quoted separators, escaped
        // quotes, a quote in a value that is not quoted, and a closing quote followed by other characters
        for (var length = 0; length < 140; length++)
        {
            var value = new string('a', length);
            var text = "\"" + value + "\",b,c,\"d,e\",f\"g,h,\"i\"\"j\",k,\"l\"m,n,o\n" +
                "p,\"" + value + ",\"\"\",q,r,s,t,u,v,w,x,y,z\r\n" +
                "\"" + value + "\"\n\"\",\"\",,\"\"\"\",\"\r\n\",1,2,3,4,5,6,7,8,9";
            var expected = ReferenceParser.Parse(text, ',', '"');
            var actual = ReadAll(text, kind, new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize, BufferSize = 1 + (length % 13) });
            Assert.Equal(Describe(expected), Describe(actual), $"Input: {text.ReplaceLineEndings("\\n")}");
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void EscapedQuotesAtAllPositions(ReaderKind kind, int vectorSize)
    {
        // Doubled quotes at every position of quoted values of every length, before and after quoted values without doubled quotes in the same
        // record, with text after the closing quote, and a value that is not closed
        var options = new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize };
        for (var length = 0; length < 150; length++)
        {
            var sb = new StringBuilder();
            for (var position = 0; position <= length; position += 1 + (length / 30))
            {
                var value = new string('a', position) + "\"\"" + new string('b', length - position);
                sb.Append('"').Append(value).Append("\",\"").Append(value).Append("\"\"\"").Append(value).Append("\"c,\"\"\"\",x\n");
            }

            sb.Append('"').Append('d', length).Append("\"\"e");
            var text = sb.ToString();
            var expected = ReferenceParser.Parse(text, ',', '"');
            var actual = ReadAll(text, kind, options);
            Assert.Equal(Describe(expected), Describe(actual), $"Input: {text.ReplaceLineEndings("\\n")}");
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void QuotedLineTerminatorsAtAllPositions(ReaderKind kind, int vectorSize)
    {
        // The line terminators of the quoted values are counted, wherever they are in the SIMD blocks: a carriage return and the line feed after it, which
        // can be in the next block, are one line. The last value of a record is followed by records in the same block.
        foreach (var newLine in (string[])["\n", "\r\n", "\r", "\n\r", "\r\r\n\n"])
        {
            var lineCount = newLine is "\n\r" ? 2 : newLine is "\r\r\n\n" ? 3 : 1;
            foreach (var trim in (CsvTrimOptions[])[CsvTrimOptions.None, CsvTrimOptions.Outer])
            {
                for (var length = 0; length < 140; length++)
                {
                    var value = new string('a', length) + newLine + "b";
                    var text = $"\"{value}\",\"\"\"{newLine}\"\"\",c\r\nd,\"{newLine}\"\ne\n\"{value}{value}\"\nf";
                    string[][] expected = [[value, $"\"{newLine}\"", "c"], ["d", newLine], ["e"], [value + value], ["f"]];
                    long[] expectedLines = [1, 2 + (2 * lineCount), 3 + (3 * lineCount), 4 + (3 * lineCount), 5 + (5 * lineCount)];

                    var options = new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize, Trim = trim, BufferSize = length % 2 is 0 ? 1 + (length % 13) : CsvReaderOptions.DefaultBufferSize };
                    Assert.Equal(Describe(expected), Describe(ReadAll(text, kind, options)), $"Input: {text}");
                    Assert.Equal(expectedLines, ReadLineNumbers(text, kind, options), $"Input: {text}");
                }
            }
        }

        static List<long> ReadLineNumbers(string text, ReaderKind kind, CsvReaderOptions options)
        {
            var result = new List<long>();
            if (kind is ReaderKind.Utf16Memory or ReaderKind.Utf16TextReader or ReaderKind.Utf16ChunkedTextReader)
            {
                using var reader = kind is ReaderKind.Utf16Memory ? CsvReader.CreateFromString(text, options) : CsvReader.Create(new StringReader(text), options);
                while (reader.Read())
                {
                    result.Add(reader.LineNumber);
                }
            }
            else
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                using var reader = kind is ReaderKind.Utf8Memory ? Utf8CsvReader.Create(bytes, options) : Utf8CsvReader.Create(new MemoryStream(bytes), options);
                while (reader.Read())
                {
                    result.Add(reader.LineNumber);
                }
            }

            return result;
        }
    }

    [Fact]
    public void Unescape_VectorizedAndScalar()
    {
        // The vectorized path gives the values of a simple loop, whatever the elements after the content, for every length and in runs of quotes
#pragma warning disable CA5394 // The data of the test is not security sensitive
        var random = new Random(42);
        for (var i = 0; i < 20_000; i++)
        {
            var content = new char[random.Next(i % 50 is 0 ? 1000 : 80)];
            var quotePercent = random.Next(4) switch { 0 => 2, 1 => 20, 2 => 80, _ => 100 };
            for (var j = 0; j < content.Length; j++)
            {
                content[j] = random.Next(100) < quotePercent ? '"' : (char)('a' + random.Next(26));
            }

            // Pairs of quotes, so that the content does not end at its first quotes
            var text = i % 4 is 0 ? new string(content) : new string(content).Replace("\"", "\"\"", StringComparison.Ordinal) + (i % 4 is 1 ? "" : "\"");
            var expected = new StringBuilder();
            var position = 0;
            for (; position < text.Length; position++)
            {
                if (text[position] == '"' && (++position == text.Length || text[position] != '"'))
                    break;

                expected.Append(text[position]);
            }

            expected.Append(text.AsSpan(position));
            var source = text + new string(i % 3 is 0 ? '"' : ',', random.Next(40));
            foreach (var vectorized in (bool[])[false, true])
            {
                var destination = new char[text.Length + random.Next(40)];
                var written = CsvSimd.Unescape(source.AsSpan(), text.Length, destination, '"', vectorized);
                Assert.Equal(expected.ToString(), new string(destination, 0, written), $"Input: {text}");

                var utf8Destination = new byte[text.Length + random.Next(40)];
                written = CsvSimd.Unescape(Encoding.UTF8.GetBytes(source).AsSpan(), text.Length, utf8Destination, (byte)'"', vectorized);
                Assert.Equal(expected.ToString(), Encoding.UTF8.GetString(utf8Destination, 0, written), $"Input: {text}");
            }
        }
#pragma warning restore CA5394

        Assert.Throws<ArgumentException>(() => CsvSimd.Unescape("abc".AsSpan(), 3, new char[2], '"', vectorized: true));
    }

    [Fact]
    public void ToStringArray_OneCharacter()
    {
        // The strings of one ASCII character are shared, the other ones are not in the table
        foreach (var poolStrings in (bool[])[false, true])
        {
            var options = new CsvReaderOptions { HasHeaderRow = false, PoolStrings = poolStrings };
            var values = Enumerable.Range(0, 0x100).Select(c => (char)c).Where(c => c is not (',' or '"' or '\r' or '\n')).Append('\u0141').Append('日').Select(c => c.ToString()).ToArray();
            var text = string.Join(',', values);
            using var reader = CsvReader.CreateFromString(text, options);
            Assert.True(reader.Read());
            Assert.Equal(values, reader.Current.ToStringArray());

            using var utf8Reader = Utf8CsvReader.Create(Encoding.UTF8.GetBytes(text), options);
            Assert.True(utf8Reader.Read());
            Assert.Equal(values, utf8Reader.Current.ToStringArray());
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void NullSeparatorAndQuote(ReaderKind kind, int vectorSize)
    {
        // The SIMD path narrows the code units from U+8000 to 0x00: a separator or a quote U+0000 must not match them
        for (var length = 1; length < 140; length += 7)
        {
            var value = string.Concat(Enumerable.Range(0, length).Select(i => (char)(i % 3 == 0 ? 0x8000 + i : 'a' + (i % 26))));
            var text = value + "\0" + value + "\n" + value + "\0\"" + value + "\0\"\n";
            var expected = ReferenceParser.Parse(text, '\0', '"');
            var actual = ReadAll(text, kind, new CsvReaderOptions { HasHeaderRow = false, Separator = '\0', VectorSize = vectorSize });
            Assert.Equal(Describe(expected), Describe(actual), $"Length: {length}");

            text = value + ";\0" + value + ";" + value + "\0\0\0\n";
            expected = ReferenceParser.Parse(text, ';', '\0');
            actual = ReadAll(text, kind, new CsvReaderOptions { HasHeaderRow = false, Separator = ';', Quote = '\0', VectorSize = vectorSize });
            Assert.Equal(Describe(expected), Describe(actual), $"Length: {length}");
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void CommentsAtAllPositions(ReaderKind kind, int vectorSize)
    {
        // Comment lines of every length after records of every length, so that they start and end anywhere in a SIMD block
        for (var recordLength = 0; recordLength < 70; recordLength += 3)
        {
            for (var commentLength = 0; commentLength < 70; commentLength += 5)
            {
                var record = new string('a', recordLength) + ",b";
                var text = record + "\n#" + new string('c', commentLength) + ",\"x\n" + record + "\r\n#\r\n" + record + ",\"q,\"\n";
                var expected = ReferenceParser.Parse(text, ',', '"', '#');
                var actual = ReadAll(text, kind, new CsvReaderOptions { HasHeaderRow = false, CommentCharacter = '#', VectorSize = vectorSize, BufferSize = 1 + (commentLength % 11) });
                Assert.Equal(Describe(expected), Describe(actual), $"Input: {text.ReplaceLineEndings("\\n")}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void LineNumbers(ReaderKind kind, int vectorSize)
    {
        var text = "a,\"b\r\nc\"\r\nd\n\"e\rf\"\rg";
        var lineNumbers = new List<long>();
        ReadRecords(text, kind, new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize, BufferSize = 3 }, (lineNumber, _) => lineNumbers.Add(lineNumber));
        Assert.Equal([1, 3, 4, 6], lineNumbers);
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void ManyRecordsInBlock(ReaderKind kind, int vectorSize)
    {
        // Several records end in each SIMD block. The records, their line terminators, the empty lines and the comments are at every position of the blocks,
        // in enough records for several batches, and an irregular record ends the block for the SIMD scan.
        string[] lines = ["", "a", ",", "a,bc", "", "", "#c", ",,", "é", "x,\"y\"", ""];
        CsvReaderOptions[] optionsList =
        [
            new() { HasHeaderRow = false },
            new() { HasHeaderRow = false, SkipEmptyLines = true },
            new() { HasHeaderRow = false, SkipEmptyLines = true, CommentCharacter = '#' },
            new() { HasHeaderRow = false, MaxColumnCount = 2 },
            new() { HasHeaderRow = false, BufferSize = 5, MaxRowLength = 70 },
        ];

        foreach (var newLine in (string[])["\n", "\r\n", "\r", "\r\r\n"])
        {
            // Without the quoted value, every line is regular
            foreach (var lineCount in (int[])[lines.Length, lines.Length - 2, 6, 1])
            {
                for (var length = 0; length < 70; length += lineCount == lines.Length ? 1 : 7)
                {
                    var sb = new StringBuilder();
                    sb.Append('b', length).Append(newLine);
                    for (var i = 0; i < 300; i++)
                    {
                        sb.Append(lines[i % lineCount]).Append(newLine);
                    }

                    var text = sb.ToString();
                    foreach (var options in optionsList)
                    {
                        var expected = ReadSnapshot(text, kind, options with { VectorSize = 0 });
                        var actual = ReadSnapshot(text, kind, options with { VectorSize = vectorSize });
                        Assert.Equal(expected, actual, $"Input: {text.ReplaceLineEndings("\\n")}");
                    }
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void WideRecordsOfDifferentLengths(ReaderKind kind, int vectorSize)
    {
        // The array of the positions gets full at the start, in the middle and at the end of a record, with and without quotes in the next records
        var options = new CsvReaderOptions { HasHeaderRow = false };
        foreach (var quoted in (bool[])[false, true])
        {
            for (var padding = 0; padding < 4; padding++)
            {
                var sb = new StringBuilder();
                for (var i = 0; i < 40; i++)
                {
                    sb.Append('a', padding);
                    sb.Append(',', i * 37 % 1500);
                    sb.Append(quoted && i % 7 == 6 ? "\"b\"\"\"" : "b").Append(i % 3 == 0 ? "\r\n" : "\n");
                }

                var text = sb.ToString();
                Assert.Equal(ReadSnapshot(text, kind, options with { VectorSize = 0 }), ReadSnapshot(text, kind, options with { VectorSize = vectorSize }));
                var limited = options with { MaxColumnCount = 700 };
                Assert.Equal(ReadSnapshot(text, kind, limited with { VectorSize = 0 }), ReadSnapshot(text, kind, limited with { VectorSize = vectorSize }));
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void ShortQuotedValuesWithQuotesAtAnyPosition(ReaderKind kind, int vectorSize)
    {
        // Every sequence of 6 quotes and characters, regular or not, at the start and at the end of the values around the lengths of the blocks that
        // unescape the short values. The value is followed by many characters, or by the end of the data.
        const int PatternLength = 6;
        var options = new CsvReaderOptions { HasHeaderRow = false };
        for (var pattern = 0; pattern < 1 << PatternLength; pattern++)
        {
            var part = string.Create(PatternLength, pattern, static (span, pattern) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = ((pattern >> i) & 1) != 0 ? '"' : (char)('a' + i);
                }
            });

            foreach (var length in (int[])[0, 1, 2, 3, 8, 9, 10, 11, 24, 25, 26, 27, 56, 57, 58])
            {
                var padding = new string('z', length);
                foreach (var value in (string[])[part + padding, padding + part])
                {
                    foreach (var end in (string[])["", ",\"\"\"\"," + new string('y', 70)])
                    {
                        var text = "\"" + value + "\"" + end;
                        var expected = ReadSnapshot(text, kind, options with { VectorSize = 0 });
                        Assert.Equal(expected, ReadSnapshot(text, kind, options with { VectorSize = vectorSize }), $"Input: {text}");
                    }
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void ValuesOfRecordReadInAnyOrder(ReaderKind kind, int vectorSize)
    {
        // The unescaped values of a record stay valid while the other values are read, in any order and several times, and the raw values do not change
        const int ColumnCount = 24;
        for (var length = 0; length < 80; length++)
        {
            var values = Enumerable.Range(0, ColumnCount).Select(i => (i % 4) switch
            {
                0 => new string('a', length) + "\"" + (char)('a' + i),
                1 => "\"\"" + new string('b', length),
                2 => new string('c', i),
                _ => "\u00E9,\"" + new string('d', length / 2) + "\"",
            }).ToArray();
            var raw = values.Select(value => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"").ToArray();
            var line = string.Join(',', raw);
            var text = line + "\n" + line;
            var options = new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize, BufferSize = 16 };
            if (kind is ReaderKind.Utf16Memory or ReaderKind.Utf16TextReader or ReaderKind.Utf16ChunkedTextReader)
            {
                using var reader = kind is ReaderKind.Utf16Memory ? CsvReader.CreateFromString(text, options) : CsvReader.Create(new ChunkedTextReader(text), options);
                for (var record = 0; record < 2; record++)
                {
                    Assert.True(reader.Read());
                    var current = reader.Current;
                    var last = current[ColumnCount - 1].Span;
                    var first = current[0].Span;
                    for (var i = ColumnCount - 1; i >= 0; i--)
                    {
                        Assert.Equal(values[i], current[i].Span.ToString());
                        Assert.Equal(raw[i], current[i].RawSpan.ToString());
                        Assert.Equal(values[i], current[i].ToString());
                    }

                    Assert.Equal(values[^1], last.ToString());
                    Assert.Equal(values[0], first.ToString());
                    Assert.Equal(line, current.RawSpan.ToString());
                }
            }
            else
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                using var reader = kind is ReaderKind.Utf8Memory ? Utf8CsvReader.Create(bytes, options) : Utf8CsvReader.Create(new ChunkedStream(bytes), options);
                for (var record = 0; record < 2; record++)
                {
                    Assert.True(reader.Read());
                    var current = reader.Current;
                    var last = current[ColumnCount - 1].Utf8Span;
                    var first = current[0].Utf8Span;
                    for (var i = ColumnCount - 1; i >= 0; i--)
                    {
                        Assert.Equal(values[i], Encoding.UTF8.GetString(current[i].Utf8Span));
                        Assert.Equal(raw[i], Encoding.UTF8.GetString(current[i].RawUtf8Span));
                        Assert.Equal(values[i], current[i].ToString());
                    }

                    Assert.Equal(values[^1], Encoding.UTF8.GetString(last));
                    Assert.Equal(values[0], Encoding.UTF8.GetString(first));
                    Assert.Equal(line, Encoding.UTF8.GetString(current.RawUtf8Span));
                }
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void InvalidTextInQuotedValues(int vectorSize)
    {
        // The values are not validated: the lone surrogates and the invalid bytes stay around the quotes that are removed
        var options = new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize };
        for (var length = 0; length < 70; length++)
        {
            var padding = new string('a', length);
            using (var reader = CsvReader.CreateFromString($"\"\uD800\"\"{padding}\uDC00\",b\uD83D,\"\u0122\"\"\"\n", options))
            {
                Assert.True(reader.Read());
                Assert.True(reader.Current[0].Span.SequenceEqual($"\uD800\"{padding}\uDC00"));
                Assert.True(reader.Current[1].Span.SequenceEqual("b\uD83D"));
                Assert.True(reader.Current[2].Span.SequenceEqual("\u0122\"")); // The low byte of U+0122 is the one of the quote
                Assert.False(reader.Read());
            }

            byte[] value = [0xFF, (byte)'"', .. Encoding.ASCII.GetBytes(padding), 0xC3];
            using (var reader = Utf8CsvReader.Create((byte[])[(byte)'"', 0xFF, (byte)'"', .. value.AsSpan(1), (byte)'"', (byte)',', 0x80, (byte)'\n'], options))
            {
                Assert.True(reader.Read());
                Assert.True(reader.Current[0].Utf8Span.SequenceEqual(value));
                Assert.True(reader.Current[1].Utf8Span.SequenceEqual((byte[])[0x80]));
                Assert.False(reader.Read());
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void RandomRecordsReadAsWithoutSimd(ReaderKind kind, int vectorSize)
    {
        // The SIMD scan reads the regular records and leaves the others to the general scan, from their start: records of every shape, whose quotes
        // and line terminators fall anywhere in the blocks, give the same values, line numbers and errors as without SIMD
        string[] values = ["", "a", "abc", "\"\"", "\"a\"", "\"a,b\"", "\"a\"\"b\"", "\"\"\"\"", "\"a\r\nb\"", "\"a\nb\"", "a\"b", "\"a\"b", " \"a\" ", "\"a", "#a", "é😀", new string('x', 40), "\"" + new string('y', 70) + "\""];
        string[] terminators = ["\n", "\r\n", "\r", "\n\n"];
        CsvReaderOptions[] optionsList =
        [
            new() { HasHeaderRow = false },
            new() { HasHeaderRow = false, Strict = true },
            new() { HasHeaderRow = false, BadDataHandler = _ => CsvBadDataAction.Skip },
            new() { HasHeaderRow = false, SkipEmptyLines = true },
            new() { HasHeaderRow = false, Trim = CsvTrimOptions.All },
            new() { HasHeaderRow = false, CommentCharacter = '#' },
            new() { HasHeaderRow = false, MaxRowLength = 150, BufferSize = 16 },
        ];

        var random = new Random(42);
        for (var iteration = 0; iteration < 40; iteration++)
        {
            // The quotes that make a record irregular are rare in most documents: the general scan reads these records, and the next ones go back to
            // the SIMD scan
            var irregular = random.Next(4) == 0 ? values.Length : 13;
            var sb = new StringBuilder();
            var recordCount = random.Next(1, 200);
            for (var record = 0; record < recordCount; record++)
            {
                var columnCount = random.Next(0, 10);
                for (var column = 0; column < columnCount; column++)
                {
                    if (column > 0)
                    {
                        sb.Append(',');
                    }

                    var value = values[random.Next(random.Next(20) == 0 ? values.Length : irregular)];
                    sb.Append(value);
                }

                sb.Append(terminators[random.Next(terminators.Length)]);
            }

            var text = sb.ToString();
            foreach (var options in optionsList)
            {
                var expected = ReadSnapshot(text, kind, options with { VectorSize = 0 });
                var actual = ReadSnapshot(text, kind, options with { VectorSize = vectorSize });
                Assert.Equal(expected, actual, $"Input: {text.ReplaceLineEndings("\\n")}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void RandomTrimmedRecordsReadAsWithoutSimd(ReaderKind kind, int vectorSize)
    {
        // With CsvTrimOptions.Outer, the SIMD scan reads the spaces before an opening quote and after a closing quote: runs of spaces of any length,
        // that cross the blocks, around values that are quoted or not, give the same values, line numbers and errors as without SIMD
        string[] contents = ["", "a", "a b", "\"a\"", "\"a,b\"", "\"a\"\"b\"", "\"\"", "\" a \"", "\"a\nb\"", "\"a\"b", "a\"b", "\"a\" b", "\"a\" \"b\"", "\"a\" \"b,c\"", "a \"b,c\"", "é"];
        string[] terminators = ["\n", "\r\n", "\r"];
        CsvReaderOptions[] optionsList =
        [
            new() { HasHeaderRow = false, Trim = CsvTrimOptions.Outer },
            new() { HasHeaderRow = false, Trim = CsvTrimOptions.All },
            new() { HasHeaderRow = false, Trim = CsvTrimOptions.Outer, Strict = true },
            new() { HasHeaderRow = false, Trim = CsvTrimOptions.Outer, BadDataHandler = _ => CsvBadDataAction.Skip },
        ];

        var random = new Random(42);
        for (var iteration = 0; iteration < 40; iteration++)
        {
            // Most values are regular; the irregular ones (from index 8) are read by the general scan
            var irregular = random.Next(4) == 0 ? contents.Length : 8;
            var sb = new StringBuilder();
            var recordCount = random.Next(1, 100);
            for (var record = 0; record < recordCount; record++)
            {
                var columnCount = random.Next(1, 10);
                for (var column = 0; column < columnCount; column++)
                {
                    if (column > 0)
                    {
                        sb.Append(',');
                    }

                    sb.Append(' ', GetSpaceCount());
                    sb.Append(contents[random.Next(irregular)]);
                    sb.Append(' ', GetSpaceCount());
                }

                sb.Append(terminators[random.Next(terminators.Length)]);
            }

            var text = sb.ToString();
            foreach (var options in optionsList)
            {
                var expected = ReadSnapshot(text, kind, options with { VectorSize = 0 });
                var actual = ReadSnapshot(text, kind, options with { VectorSize = vectorSize });
                Assert.Equal(expected, actual, $"Input: {text.ReplaceLineEndings("\\n")}");
            }
        }

        int GetSpaceCount() => random.Next(4) switch
        {
            0 => 0,
            1 => 1,
            2 => random.Next(2, 8),
            _ => random.Next(8, 140),
        };
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void TrimmedRecordsWithSpaceSeparatorOrQuoteReadAsWithoutSimd(ReaderKind kind, int vectorSize)
    {
        // When the separator is a space, the spaces before a quote are separators: the quote after "y" does not open a quoted value, and the quoted
        // value of the 6th column continues after the line feed
        const string Text = " \"a\" , \"b,s\" ,     d\n y\"  ,  \"\"\"\n\"a\" b,,            ";
        var options = new CsvReaderOptions { HasHeaderRow = false, Separator = ' ', Trim = CsvTrimOptions.Outer };
        var records = ReadAll(Text, kind, options with { VectorSize = vectorSize });
        Assert.HasCount(2, records);
        Assert.HasCount(19, records[1]);
        Assert.Equal("\"\na\"", records[1][5]);

        CsvReaderOptions[] optionsList =
        [
            options,
            options with { Strict = true },
            options with { BadDataHandler = _ => CsvBadDataAction.Skip },
            new() { HasHeaderRow = false, Quote = ' ', Trim = CsvTrimOptions.Outer },
            new() { HasHeaderRow = false, Quote = ' ', Trim = CsvTrimOptions.Outer, Strict = true },
        ];

        foreach (var text in (string[])[Text, new string(' ', 40) + "\n a  b ,\"c\" , d ,  \n" + new string(' ', 70)])
        {
            foreach (var current in optionsList)
            {
                Assert.Equal(ReadSnapshot(text, kind, current with { VectorSize = 0 }), ReadSnapshot(text, kind, current with { VectorSize = vectorSize }), $"Input: {text.ReplaceLineEndings("\\n")}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(ReaderKinds))]
    public void Utf8StringsOfAsciiAndOtherRecords(ReaderKind kind, int vectorSize)
    {
        // The values of the records whose blocks are ASCII become strings without validation: a character from U+0080 anywhere, in a record or in a
        // record that shares a block with it, gives the strings of the UTF-16 reader
        for (var length = 0; length < 140; length++)
        {
            var sb = new StringBuilder();
            for (var record = 0; record < 6; record++)
            {
                sb.Append('a', length).Append(',').Append(record % 3 is 1 ? "é" : "b").Append(",\"c\"\"d\",").Append('e', record * 9).Append('\n');
            }

            sb.Append("f,😀\n");
            var text = sb.ToString();
            var expected = ReadAll(text, ReaderKind.Utf16Memory, new CsvReaderOptions { HasHeaderRow = false, VectorSize = 0 });
            var actual = ReadAll(text, kind, new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize });
            Assert.Equal(Describe(expected), Describe(actual), $"Input: {text.ReplaceLineEndings("\\n")}");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void Utf8InvalidBytesInLongRecordsAreReplaced(int vectorSize)
    {
        // A byte that is not valid UTF-8 is not ASCII: the values of its record are validated, and the invalid sequence is replaced with U+FFFD
        var ascii = new string('a', 70);
        byte[] data = [.. Encoding.UTF8.GetBytes(ascii + ",b\n"), 0x63, 0xFF, 0x2C, .. Encoding.UTF8.GetBytes("d\n" + ascii + ",e\n")];
        using var reader = Utf8CsvReader.Create(data, new CsvReaderOptions { HasHeaderRow = false, VectorSize = vectorSize });
        var records = new List<string[]>();
        while (reader.Read())
        {
            records.Add(reader.Current.ToStringArray());
        }

        Assert.Equal(Describe([[ascii, "b"], ["c�", "d"], [ascii, "e"]]), Describe([.. records]));
    }

    // The values and line numbers of the records, and the error that stops the reading
    private static string ReadSnapshot(string text, ReaderKind kind, CsvReaderOptions options)
    {
        var sb = new StringBuilder();
        try
        {
            ReadRecords(text, kind, options, (lineNumber, values) => sb.Append(lineNumber).Append(':').Append(Describe([values])).Append('\n'));
        }
        catch (CsvException ex)
        {
            sb.Append("Error ").Append(ex.RowIndex).Append(' ').Append(ex.LineNumber).Append(' ').Append(ex.ColumnIndex);
        }

        return sb.ToString();
    }

    private static IEnumerable<(string Input, string[][] Expected)> GetScenarios()
    {
        yield return ("", []);
        yield return ("\n", [[]]);
        yield return ("a", [["a"]]);
        yield return ("a\n", [["a"]]);
        yield return ("a\r\nb\rc\nd", [["a"], ["b"], ["c"], ["d"]]);
        yield return (",", [["", ""]]);
        yield return ("a,b,", [["a", "b", ""]]);
        yield return ("\n\na", [[], [], ["a"]]);
        yield return ("\"\"", [[""]]);
        yield return ("\"a,b\",c", [["a,b", "c"]]);
        yield return ("\"a\"\"b\"", [["a\"b"]]);
        yield return ("\"a\nb\"\nc", [["a\nb"], ["c"]]);
        yield return ("\"a\r\nb\"", [["a\r\nb"]]);
        yield return ("a\"b,c", [["a\"b", "c"]]);
        yield return ("\"a\"b\"c\"", [["ab\"c\""]]);
        yield return ("\"unterminated,\nvalue", [["unterminated,\nvalue"]]);
        yield return ("\"a\r", [["a\r"]]);
        yield return ("a,\"\"\"\"", [["a", "\""]]);
        yield return ("é,ü\n😀,\"x😀\"", [["é", "ü"], ["😀", "x😀"]]);
    }

    private static string[][] ReadAll(string text, ReaderKind kind, CsvReaderOptions options)
    {
        var result = new List<string[]>();
        ReadRecords(text, kind, options, (_, values) => result.Add(values));
        return [.. result];
    }

    private static void ReadRecords(string text, ReaderKind kind, CsvReaderOptions options, Action<long, string[]> onRecord)
    {
        switch (kind)
        {
            case ReaderKind.Utf16Memory:
                using (var reader = CsvReader.CreateFromString(text, options))
                {
                    while (reader.Read())
                    {
                        onRecord(reader.LineNumber, reader.Current.ToStringArray());
                    }
                }

                break;

            case ReaderKind.Utf16TextReader:
            case ReaderKind.Utf16ChunkedTextReader:
                using (var reader = CsvReader.Create(kind is ReaderKind.Utf16TextReader ? new StringReader(text) : new ChunkedTextReader(text), options))
                {
                    while (reader.ReadAsync().AsTask().GetAwaiter().GetResult())
                    {
                        onRecord(reader.LineNumber, reader.Current.ToStringArray());
                    }
                }

                break;

            case ReaderKind.Utf8Memory:
                using (var reader = Utf8CsvReader.Create(Encoding.UTF8.GetBytes(text), options))
                {
                    while (reader.Read())
                    {
                        onRecord(reader.LineNumber, reader.Current.ToStringArray());
                    }
                }

                break;

            default:
                var bytes = Encoding.UTF8.GetBytes(text);
                using (var reader = Utf8CsvReader.Create(kind is ReaderKind.Utf8Stream ? new MemoryStream(bytes) : new ChunkedStream(bytes), options))
                {
                    while (reader.Read())
                    {
                        onRecord(reader.LineNumber, reader.Current.ToStringArray());
                    }
                }

                break;
        }
    }

    private static string Describe(string[][] records) => string.Join("\n", records.Select(record => "[" + string.Join("|", record.Select(value => value.ReplaceLineEndings("\\n").Replace("\r", "\\r", StringComparison.Ordinal))) + "]"));

    private sealed class ChunkedTextReader(string text) : TextReader
    {
        private int _position;

        public override int Read(Span<char> buffer)
        {
            if (_position >= text.Length || buffer.IsEmpty)
                return 0;

            var count = Math.Min(Math.Min(buffer.Length, 1 + (_position % 3)), text.Length - _position);
            text.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
    }

    private sealed class ChunkedStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1 + (int)(Position % 3))]);
    }

    private sealed class AsynchronousStream(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            return Read(buffer.Span);
        }
    }

    private sealed class ShortFirstReadStream(byte[] data, int firstReadLength) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Position is 0 ? Math.Min(count, firstReadLength) : count);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DisposeAsync_Stream(bool utf8, bool leaveOpen)
    {
        var stream = new TrackedDisposalStream("a\n1"u8.ToArray());
        if (utf8)
        {
            await using var reader = Utf8CsvReader.Create(stream, leaveOpen: leaveOpen);
            Assert.True(await reader.ReadAsync());
        }
        else
        {
            await using var reader = CsvReader.Create(stream, leaveOpen: leaveOpen);
            Assert.True(await reader.ReadAsync());
        }

        Assert.Equal(leaveOpen ? [] : ["DisposeAsync"], stream.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Dispose_Stream(bool utf8, bool leaveOpen)
    {
        var stream = new TrackedDisposalStream("a\n1"u8.ToArray());
        if (utf8)
        {
            using var reader = Utf8CsvReader.Create(stream, leaveOpen: leaveOpen);
            Assert.True(reader.Read());
        }
        else
        {
            using var reader = CsvReader.Create(stream, leaveOpen: leaveOpen);
            Assert.True(reader.Read());
        }

        Assert.Equal(leaveOpen ? [] : ["Dispose"], stream.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_TextReader(bool leaveOpen)
    {
        var textReader = new AsyncDisposableTextReader("a\n1");
        await using (var reader = CsvReader.Create(textReader, leaveOpen: leaveOpen))
        {
            Assert.True(await reader.ReadAsync());
        }

        Assert.Equal(leaveOpen ? [] : ["DisposeAsync"], textReader.Calls);

        // A reader without asynchronous disposal
        var stringReader = new StringReader("a\n1");
        await using (var reader = CsvReader.Create(stringReader, leaveOpen: leaveOpen))
        {
            Assert.True(await reader.ReadAsync());
        }

        Assert.Equal(!leaveOpen, Record.Exception(() => stringReader.Read()) is ObjectDisposedException);
    }

    [Fact]
    public async Task ReadAfterDisposeAsync()
    {
        var reader = CsvReader.CreateFromString("a\n1");
        Assert.True(reader.Read());
        await reader.DisposeAsync();
        await reader.DisposeAsync();
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => reader.Read());
        Assert.Throws<InvalidOperationException>(() => reader.Current.ColumnCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The parser disposes the source, which throws")]
    public async Task Dispose_SourceThrows(bool async)
    {
        var parser = new CsvParser<byte>(CsvReaderOptions.Default, new StreamCsvSource(new TrackedDisposalStream(Encoding.UTF8.GetBytes("a\n\"" + new string('b', 100_000) + "\"\"\"")) { ThrowOnDispose = true }, leaveOpen: false), default);
        Assert.True(parser.Read());
        parser.GetField(0, out var value, out _, out _);
        Assert.HasCount(100_001, value.ToArray());
        Assert.NotNull(GetPrivateField("_buffer"));
        Assert.NotNull(GetPrivateField("_scratch"));

        var exception = async
            ? await Assert.ThrowsAsync<IOException>(async () => await parser.DisposeAsync())
            : Assert.Throws<IOException>(parser.Dispose);

        // The exception of the source is thrown, and the buffers are returned to the pool
        Assert.Equal("Dispose", exception.Message);
        Assert.Null(GetPrivateField("_buffer"));
        Assert.Null(GetPrivateField("_scratch"));
        Assert.Empty((int[])GetPrivateField("_columnEnds")!);
        Assert.Empty((Array)GetPrivateField("_rows")!);

        parser.Dispose();
        await parser.DisposeAsync();

        object? GetPrivateField(string name) => typeof(CsvParser<byte>).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(parser);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(17)]
    public void Header_ColumnNamesAreReadOnly(int count)
    {
        var names = string.Join(',', Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"C{i}")));
        using var reader = CsvReader.CreateFromString(names + "\n" + names);
        Assert.True(reader.Read());

        var header = reader.Header!;
        Assert.IsNotAssignableTo<string[]>(header.ColumnNames);
        Assert.Same(header.ColumnNames, header.ColumnNames);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)header.ColumnNames)[0] = "Changed");
        Assert.Equal(names, string.Join(',', header.ColumnNames));
        Assert.Equal(0, header.IndexOf("C0"));
        Assert.Equal(-1, header.IndexOf("Changed"));
    }

    private sealed class TrackedDisposalStream(byte[] data) : MemoryStream(data)
    {
        public List<string> Calls { get; } = [];

        public bool ThrowOnDispose { get; init; }

        protected override void Dispose(bool disposing)
        {
            Calls.Add("Dispose");
            if (ThrowOnDispose)
                throw new IOException("Dispose");

            base.Dispose(disposing);
        }

        [SuppressMessage("Usage", "CA2215:Dispose methods should call base class dispose", Justification = "The base method calls Dispose, which the tests track")]
        public override ValueTask DisposeAsync()
        {
            Calls.Add("DisposeAsync");
            return ThrowOnDispose ? ValueTask.FromException(new IOException("Dispose")) : ValueTask.CompletedTask;
        }
    }

    private sealed class AsyncDisposableTextReader(string text) : StringReader(text), IAsyncDisposable
    {
        public List<string> Calls { get; } = [];

        protected override void Dispose(bool disposing)
        {
            Calls.Add("Dispose");
            base.Dispose(disposing);
        }

        public ValueTask DisposeAsync()
        {
            Calls.Add("DisposeAsync");
            return ValueTask.CompletedTask;
        }
    }
}
