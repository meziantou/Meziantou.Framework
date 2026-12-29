using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Tds;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;

namespace Meziantou.Framework.TdsServer.Fuzz;

/// <summary>
/// The bulk loads of <c>SqlBulkCopy</c>: the statements it sends before the rows, and the rows, a COLMETADATA token, ROW
/// tokens and a DONE token. The client encodes the rows as the server encodes a result set.
/// </summary>
public static partial class TdsServerFuzzTargets
{
    private const ushort DoneCount = 0x0010;

    private const string InsertBulkPrefix = "insert bulk ";

    /// <summary>The length of the longest text that is compared with the reference expressions, whose time is quadratic.</summary>
    private const int MaxReferenceLength = 512;

    /// <summary>The columns of every destination table of the connection-level targets, some of which declare their size.</summary>
    private static readonly TdsColumn[] BulkLoadTableColumns =
    [
        new("Id", TdsColumnType.Int32, isNullable: false),
        new("Name", TdsColumnType.NVarChar),
        new("Short", TdsColumnType.NVarChar) { MaxLength = 5 },
        new("Amount", TdsColumnType.Decimal),
        new("Price", TdsColumnType.Decimal) { Scale = 2 },
        new("Data", TdsColumnType.Binary),
        new("Small", TdsColumnType.Binary) { MaxLength = 3 },
        new("Key", TdsColumnType.Guid),
        new("Created", TdsColumnType.DateTime2),
        new("Old", TdsColumnType.DateTime),
        new("Doc", TdsColumnType.Xml),
        new("Json", TdsColumnType.Json),
    ];

    // Characters below 0x80 only (a text dictionary is written as UTF-8): the tokens (COLMETADATA 0x81, ROW 0xD1, DONE 0xFD) and the
    // types above it are in the seeds. These are the fixed-length types, the TYPE_INFO of the nullable ones, and the
    // user type and flags of a column.
    private static readonly string[] BulkLoadTokens =
    [
        "\u0000\u0000\u0000\u0000\u0000\u0000", "\u0000\u0000\u0000\u0000\u0001\u0000", "\u0001\u0000", "\u0002\u0000", "\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000",
        "0", "4", "8", "\u007F", "2", ";", ">", "z", "<", ":", "=",
        "&\u0001", "&\u0002", "&\u0004", "&\u0008", "h\u0001", "m\u0004", "m\u0008", "n\u0004", "n\u0008", "o\u0004", "o\u0008", "$\u0010",
        "j\u0011&\u000A", "l\u0011&\u000A", "l\u0005\u0009\u0002", "(", ")\u0007", "*\u0007", "+\u0007", "\u0009\u0004\u00004", "\u0000\u0000\u0000\u0000\u0000",
        "\u0002I\u0000d\u0000", "\u0004N\u0000a\u0000m\u0000e\u0000",
    ];

    private static readonly string[] BulkCopyCommandTokens =
    [
        "insert bulk ", "INSERT BULK ", " with (", " WITH (", "TABLOCK", "CHECK_CONSTRAINTS", "FIRE_TRIGGERS", "KEEP_NULLS", "KEEP_IDENTITY", "ORDER(", " ASC", " DESC", "ROWS_PER_BATCH = ", "KILOBYTES_PER_BATCH = ",
        "[", "]", "]]", "\"", "\"\"", ".", "..", "(", ")", ", ", "'", "''", " ", "\n", "\t", "[dbo].", "[sales].[Order Lines]", "db..", "[Id] Int", " NVarChar(max) COLLATE SQL_Latin1_General_CP1_CI_AS", " Decimal(38,10)",
        "select @@trancount; SET FMTONLY ON select * from ", " SET FMTONLY OFF", " exec ..sp_tablecollations_100 N'", "SELECT @@TRANCOUNT;", "OBJECT_ID('", "')", "#Column_Aliases", "SET FMTONLY ON", "SET FMTONLY OFF",
    ];

    // The query SqlClient 7.1 sends to read the columns of [sales].[Order Lines]
    private const string SqlClientMetadataQuery = """
        SELECT @@TRANCOUNT;

        DECLARE @Object_ID INT = OBJECT_ID('[sales].[Order Lines]');
        DECLARE @Column_Name_Query_SELECT NVARCHAR(MAX);
        DECLARE @Column_Name_Query_FILTER NVARCHAR(MAX);
        DECLARE @Column_Name_Query_SORT NVARCHAR(MAX);
        DECLARE @Column_Name_Query NVARCHAR(MAX);
        DECLARE @Column_Names NVARCHAR(MAX) = NULL;
        DECLARE @Has_Sys_All_Columns_Permissions INT = HAS_PERMS_BY_NAME('.[sys].[all_columns]', 'OBJECT', 'SELECT');

        CREATE TABLE #Column_Aliases
        (
            [Canonical_Column_Name] SYSNAME,
            [Canonical_Column_Id] INT,
            [Aliased_Column_Name] SYSNAME
        )

        IF CAST(SERVERPROPERTY('EngineEdition') AS INT) = 6
        BEGIN
            SET @Column_Name_Query_SELECT = N'SELECT @Column_Names = STRING_AGG(CAST(QUOTENAME([name]) AS NVARCHAR(MAX)), '', '') WITHIN GROUP (ORDER BY [column_id] ASC)';
            SET @Column_Name_Query_SORT = N'';
        END
        ELSE
        BEGIN
            SET @Column_Name_Query_SELECT = 'SELECT @Column_Names = COALESCE(@Column_Names + '', '', '''') + QUOTENAME([name])';
            SET @Column_Name_Query_SORT = N'ORDER BY [column_id] ASC';
        END

        IF @Has_Sys_All_Columns_Permissions = 1
        BEGIN
            IF EXISTS (SELECT TOP 1 * FROM .[sys].[all_columns] WHERE [object_id] = OBJECT_ID('.[sys].[all_columns]') AND [name] = 'graph_type')
            BEGIN
                SET @Column_Name_Query_FILTER = N'WHERE [object_id] = @Object_ID AND COALESCE([graph_type], 0) NOT IN (1, 3, 4, 6, 7)';
            END
            ELSE
            BEGIN
                SET @Column_Name_Query_FILTER = N'WHERE [object_id] = @Object_ID';
            END
            SET @Column_Name_Query = @Column_Name_Query_SELECT + ' FROM .[sys].[all_columns] ' + @Column_Name_Query_FILTER + ' ' + @Column_Name_Query_SORT + ';'

            EXEC sp_executesql @Column_Name_Query, N'@Object_ID INT, @Column_Names NVARCHAR(MAX) OUTPUT', @Object_ID = @Object_ID, @Column_Names = @Column_Names OUTPUT;
        END

        SELECT @Column_Names = COALESCE(@Column_Names, '*');

        SET FMTONLY ON;
        EXEC(N'SELECT ' + @Column_Names + N' FROM [sales].[Order Lines]');
        SET FMTONLY OFF;

        EXEC ..sp_tablecollations_100 N'[sales].[Order Lines]';

        SELECT [Canonical_Column_Name], [Aliased_Column_Name]
        FROM #Column_Aliases
        ORDER BY [Canonical_Column_Id] ASC

        DROP TABLE #Column_Aliases
        """;

    private const string SqlClientInsertBulk = "insert bulk [sales].[Order Lines] ([Id] Int, [Count] BigInt, [Flag] Bit, [Ratio] Float, [Amount] Decimal(38,10), [Name] NVarChar(max) COLLATE SQL_Latin1_General_CP1_CI_AS, [Data] VarBinary(max), [Key] UniqueIdentifier, [Created] DateTime2(7), [Updated] DateTimeOffset(7)) with (KEEP_NULLS, TABLOCK)";

    // The rows SqlClient 7.1 sends for the insert bulk statement above: Alice, then a row of NULL values
    private const string SqlClientBulkLoad =
        "810A0000000000000038024900640000000000010026080543006F0075006E00740000000000010068010446006C00610067000000000001006D080552006100" +
        "740069006F000000000001006C11260A0641006D006F0075006E007400000000000100E7FFFF0904D00034044E0061006D006500000000000100A5FFFF044400" +
        "6100740061000000000001002410034B00650079000000000001002A070743007200650061007400650064000000000001002B07075500700064006100740065" +
        "006400D101000000080A00000000000000010108000000000000E03F110100A082711F0100000000000000000000FEFFFFFFFFFFFFFF0A00000041006C006900" +
        "6300650000000000FEFFFFFFFFFFFFFF030000000102030000000010FF19966F868B11D0B42D00C04FC964FF08071768B71946460B0A80824D0C2BC3460B7800" +
        "D10200000000000000FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF000000FD0000000000000000";

    // The rows SqlClient 7.1 sends for nvarchar(5), datetime, money, date, time, xml (described as nvarchar(max) without
    // collation), tinyint, smallint, real and json (described as varchar(max) without collation) columns
    private const string SqlClientBulkLoadTypes =
        "810B00000000000000380249006400000000000100E70A000904D0003405530068006F00720074000000000001006F08034F006C0064000000000001006E0805" +
        "50007200690063006500000000000100280344006100790000000000010029070543006C006F0063006B00000000000100E7FFFF00000000000344006F006300" +
        "0000000000003004540069006E007900000000000000340553006D0061006C006C000000000000003B045200650061006C00000000000100A7FFFF0000000000" +
        "044A0073006F006E00D101000000060061006200630008AD8E00005F8F3200080000000040E201000380460B05008C87F9C4FEFFFFFFFFFFFFFF1E000000FFFE" +
        "3C006100200062003D002200310022003E0078003C002F0061003E0000000000FF00800000C03FFEFFFFFFFFFFFFFF070000007B2261223A317D00000000D102" +
        "000000FFFF00000000FFFFFFFFFFFFFFFF00000000000000FFFFFFFFFFFFFFFFFD0000000000000000";

    /// <summary>
    /// The input is the payload of a BULK LOAD message, read as a client of TDS 7.4 and of TDS 7.1 sends it. A payload the
    /// parser accepts ends with its DONE token: a shorter one is rejected, and the bytes that follow it are ignored. Then
    /// the input describes a result set, as for the serializer: the rows of the result set the server sends are the rows a
    /// client sends, so the parser must read back the columns and the values.
    /// </summary>
    [FuzzTarget("tds-bulk-load")]
    [FuzzSeedSource(nameof(GetBulkLoadSeeds))]
    [FuzzDictionary(nameof(BulkLoadTokens))]
    internal static void BulkLoad(ReadOnlySpan<byte> data)
    {
        foreach (var protocol in (TdsClientProtocol[])[LatestProtocolWithJson, new(TdsClientProtocol.Tds71, IsJsonSupported: false)])
        {
            if (TryParseBulkLoad(data, protocol) is not { } parsed)
                continue;

            CheckBulkLoad(parsed);

            // The shortest prefix the parser accepts ends with the DONE token
            var (low, high) = (0, data.Length);
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (TryParseBulkLoad(data[..(middle + 1)], protocol) is null)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            var end = low + 1;
            FuzzAssert.Equal((byte)0xFD, data[end - 1], "The bulk load data must end with a DONE token");
            FuzzAssert.True(TryParseBulkLoad(data[..(end - 1)], protocol) is null, "Bulk load data without its DONE token must be rejected");
            CheckSameBulkLoad(parsed, TryParseBulkLoad(data[..end], protocol), "The bytes after the DONE token must be ignored");
        }

        BulkLoadRoundTrip(data);
    }

    private static void BulkLoadRoundTrip(ReadOnlySpan<byte> data)
    {
        var (_, protocol, result) = ReadResult(ref data);
        if (result.ResultSets.Count == 0 || result.ResultSets[0].Columns.Count == 0)
            return;

        // The parser does not read the text, ntext and image types, which the server sends before TDS 7.2 instead of the (max) types
        if (!protocol.IsTds72OrLater)
        {
            protocol = protocol with { TdsVersion = TdsClientProtocol.Tds72 };
        }

        // Nor does it read text and ntext columns, which the server describes as varchar(max) and nvarchar(max)
        var resultSet = result.ResultSets[0];
        for (var i = 0; i < resultSet.Columns.Count; i++)
        {
            var column = resultSet.Columns[i];
            if (column.ColumnType is TdsColumnType.Text or TdsColumnType.NText)
            {
                resultSet.Columns[i] = new TdsColumn(column.Name, column.ColumnType is TdsColumnType.Text ? TdsColumnType.VarChar : TdsColumnType.NVarChar, column.IsNullable);
            }
        }

        var source = new TdsQueryResult();
        source.ResultSets.Add(resultSet);
        byte[] response;
        try
        {
            response = TdsResponseSerializer.CreateQueryResponse(source, PayloadSizePerPacket, protocol);
        }
        catch (OverflowException) when (HasOverflow(resultSet))
        {
            return;
        }

        // A result set without info messages and output parameters is a COLMETADATA token, ROW tokens and a DONE token
        var decoded = TdsWire.ReadTabularResult(response, PayloadSizePerPacket, protocol);
        FuzzAssert.True(decoded.InfoMessages.Count == 0 && decoded.Errors.Count == 0 && decoded.DoneStatuses.Count == 1 && response[0] == 0x81, "The response must hold a single result set");

        var (columns, rows) = TdsBulkLoadParser.Parse(response, protocol);
        FuzzAssert.Equal(resultSet.Columns.Count, columns.Count, "Each column of COLMETADATA must be read");
        FuzzAssert.Equal(resultSet.Rows.Count, rows.Count, "Each ROW token must be read");
        for (var i = 0; i < columns.Count; i++)
        {
            var expectedColumn = resultSet.Columns[i];
            FuzzAssert.Equal(expectedColumn.Name, columns[i].Name, "The column name must be read");
            FuzzAssert.Equal(expectedColumn.IsNullable, columns[i].IsNullable, $"The nullability of the column {expectedColumn.Name} must be read");
            FuzzAssert.Equal(GetBulkLoadColumnType(expectedColumn.ColumnType, protocol), columns[i].ColumnType, $"The type of the {expectedColumn.ColumnType} column {expectedColumn.Name} must be read");

            var scale = expectedColumn.ColumnType is TdsColumnType.Decimal ? GetDecimalScale(resultSet, i) : (byte)0;
            var fixedLength = GetFixedTextLength(resultSet, i, protocol);
            for (var row = 0; row < rows.Count; row++)
            {
                var value = resultSet.Rows[row][i];
                var expected = value is null ? null : GetWireValue(expectedColumn.ColumnType, value, scale, protocol);
                if (fixedLength > 0 && expected is string text)
                {
                    // The values of a char or nchar column are padded with spaces
                    expected = text.PadRight(fixedLength);
                }

                var actual = rows[row][i] is { } parsedValue ? GetBulkLoadWireValue(columns[i].ColumnType, parsedValue, scale, protocol) : null;
                FuzzAssert.True(AreWireValuesEqual(expected, actual), $"The value {FuzzAssert.Format(value)} of the {expectedColumn.ColumnType} column {expectedColumn.Name} must be read as {FuzzAssert.Format(expected)}, not {FuzzAssert.Format(actual)}");
            }
        }
    }

    /// <summary>Gets the type the parser reads for a column the server sends: the types sent as text are read as nvarchar.</summary>
    private static TdsColumnType GetBulkLoadColumnType(TdsColumnType columnType, TdsClientProtocol protocol) => columnType switch
    {
        TdsColumnType.Variant or TdsColumnType.UserDefined or TdsColumnType.Table => TdsColumnType.NVarChar,

        // The parser reads char, varchar and nchar values as strings, decoded with the code page of their collation
        TdsColumnType.Char or TdsColumnType.VarChar or TdsColumnType.NChar => TdsColumnType.NVarChar,
        TdsColumnType.Json when !protocol.IsJsonSupported => TdsColumnType.NVarChar,
        TdsColumnType.Date or TdsColumnType.Time or TdsColumnType.DateTime2 or TdsColumnType.DateTimeOffset when !protocol.IsTds73OrLater => TdsColumnType.NVarChar,
        _ => columnType,
    };

    /// <summary>Gets the value a client decodes from the wire for a value the parser read, as <see cref="GetWireValue"/> represents it.</summary>
    private static object GetBulkLoadWireValue(TdsColumnType columnType, object value, byte scale, TdsClientProtocol protocol)
    {
        switch (columnType, value)
        {
            // A decimal that does not fit in System.Decimal is the raw value: a sign byte and a little-endian magnitude
            case (TdsColumnType.Decimal, byte[] bytes):
                Span<byte> magnitude = stackalloc byte[16];
                magnitude.Clear();
                bytes.AsSpan(1).CopyTo(magnitude);
                return new TdsWire.DecodedDecimal(bytes[0] == 0, BinaryPrimitives.ReadUInt128LittleEndian(magnitude), scale);

            default:
                return GetWireValue(columnType, value, scale, protocol);
        }
    }

    private static (IReadOnlyList<TdsColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows)? TryParseBulkLoad(ReadOnlySpan<byte> payload, TdsClientProtocol protocol)
    {
        try
        {
            return TdsBulkLoadParser.Parse(payload.ToArray(), protocol);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static void CheckBulkLoad((IReadOnlyList<TdsColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows) bulkLoad)
    {
        foreach (var column in bulkLoad.Columns)
        {
            FuzzAssert.True(column.Name.Length > 0, "A column must have a name");
            FuzzAssert.True(Enum.IsDefined(column.ColumnType), $"Unexpected column type {column.ColumnType}");
        }

        FuzzAssert.True(bulkLoad.Columns.Count > 0 || bulkLoad.Rows.Count == 0, "Rows without columns must be rejected");
        var index = 0;
        foreach (var row in bulkLoad.Rows)
        {
            // The rows are decoded when they are used
            FuzzAssert.True(row.Select(value => FuzzAssert.Format(value)).SequenceEqual(bulkLoad.Rows[index++].Select(value => FuzzAssert.Format(value))), "A row must have the same values each time it is read");
            FuzzAssert.Equal(bulkLoad.Columns.Count, row.Count, "A row must have a value per column");
            FuzzAssert.False(row.Any(value => value is DBNull), "A SQL NULL must be null, not DBNull");
        }
    }

    private static void CheckSameBulkLoad((IReadOnlyList<TdsColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows) expected, (IReadOnlyList<TdsColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows)? actual, string message)
    {
        FuzzAssert.True(actual is not null, message);
        FuzzAssert.True(expected.Columns.Select(column => (column.Name, column.ColumnType, column.IsNullable)).SequenceEqual(actual.Value.Columns.Select(column => (column.Name, column.ColumnType, column.IsNullable))), message);
        FuzzAssert.Equal(expected.Rows.Count, actual.Value.Rows.Count, message);
        for (var row = 0; row < expected.Rows.Count; row++)
        {
            for (var i = 0; i < expected.Columns.Count; i++)
            {
                FuzzAssert.True(AreWireValuesEqual(expected.Rows[row][i], actual.Value.Rows[row][i]), message);
            }
        }
    }

    /// <summary>
    /// The input is the SQL text of a request. The statements <c>SqlBulkCopy</c> sends are recognized the same way every
    /// time, their names come from the text, and a name or a statement formatted back with quoted names is read back the same.
    /// </summary>
    [FuzzTarget("tds-bulk-copy-command")]
    [FuzzSeedSource(nameof(GetBulkCopyCommandSeeds))]
    [FuzzDictionary(nameof(BulkCopyCommandTokens))]
    internal static void BulkCopyCommand(string text)
    {
        var isInsertBulk = TdsBulkCopyCommandParser.TryParseInsertBulk(text, out var tableName, out var options);
        FuzzAssert.Equal(isInsertBulk, TdsBulkCopyCommandParser.TryParseInsertBulk(text, out var tableNameAgain, out var optionsAgain), "The insert bulk statement must be recognized the same way every time");
        if (isInsertBulk)
        {
            FuzzAssert.True(tableName is not null && tableNameAgain is not null, "A recognized insert bulk statement must have a table name");
            FuzzAssert.True(tableName.SequenceEqual(tableNameAgain) && options.SequenceEqual(optionsAgain), "The insert bulk statement must be read the same way every time");
            FuzzAssert.True(text.StartsWith(InsertBulkPrefix, StringComparison.OrdinalIgnoreCase), "An insert bulk statement must start with 'insert bulk'");
            CheckTableName(text, tableName);
            foreach (var option in options)
            {
                FuzzAssert.True(option.Length > 0 && option == option.Trim() && text.Contains(option, StringComparison.Ordinal), $"The option {FuzzAssert.Format(option)} must be a trimmed part of the statement");
            }

            var formatted = $"{InsertBulkPrefix}{FormatTableName(tableName)} ([c] Int)" + (options.Count > 0 ? $" with ({string.Join(", ", options)})" : "");
            FuzzAssert.True(TdsBulkCopyCommandParser.TryParseInsertBulk(formatted, out var formattedTableName, out var formattedOptions), $"The formatted statement {FuzzAssert.Format(formatted)} must be recognized");
            FuzzAssert.True(tableName.SequenceEqual(formattedTableName), $"The formatted statement {FuzzAssert.Format(formatted)} must have the same table name");
            FuzzAssert.True(options.SequenceEqual(formattedOptions), $"The formatted statement {FuzzAssert.Format(formatted)} must have the same options");
        }

        if (text.Length <= MaxReferenceLength)
        {
            // The scans are linear. These expressions, which are not, define what they find.
            FuzzAssert.Equal(ObjectIdRegex().Match(text) is { Success: true } objectId ? objectId.Groups["name"].Value.Replace("''", "'", StringComparison.Ordinal) : null, TdsBulkCopyCommandParser.FindObjectIdArgument(text), "The argument of OBJECT_ID must be the one the reference finds");
            FuzzAssert.Equal(FmtOnlySelectRegex().Match(text) is { Success: true } fmtOnly ? fmtOnly.Groups["name"].Value : null, TdsBulkCopyCommandParser.FindFmtOnlySelectTable(text), "The table of SET FMTONLY ON must be the one the reference finds");
        }

        var isMetadataQuery = TdsBulkCopyCommandParser.TryParseMetadataQuery(text, out var metadataTableName, out var readsColumnAliases);
        FuzzAssert.Equal(isMetadataQuery, TdsBulkCopyCommandParser.TryParseMetadataQuery(text, out var metadataTableNameAgain, out var readsColumnAliasesAgain), "The metadata query must be recognized the same way every time");
        if (!isMetadataQuery)
            return;

        FuzzAssert.True(metadataTableName is not null && metadataTableNameAgain is not null, "A recognized metadata query must have a table name");
        FuzzAssert.True(metadataTableName.SequenceEqual(metadataTableNameAgain) && readsColumnAliases == readsColumnAliasesAgain, "The metadata query must be read the same way every time");
        FuzzAssert.False(isInsertBulk, "A statement cannot be both an insert bulk statement and a metadata query");
        CheckTableName(text, metadataTableName);
        FuzzAssert.True(!readsColumnAliases || text.Contains("#Column_Aliases", StringComparison.Ordinal), "The column aliases are read only by the queries that create #Column_Aliases");

        // The query of SqlClient 7 and later declares the table in OBJECT_ID('…'), as a string literal
        var name = FormatTableName(metadataTableName);
        var objectIdQuery = $"SELECT @@TRANCOUNT;\nDECLARE @Object_ID INT = OBJECT_ID('{name.Replace("'", "''", StringComparison.Ordinal)}');\nCREATE TABLE #Column_Aliases ([Canonical_Column_Name] SYSNAME)\nSET FMTONLY ON;\nEXEC(N'SELECT * FROM {name.Replace("'", "''", StringComparison.Ordinal)}');\nSET FMTONLY OFF;";
        CheckMetadataQuery(objectIdQuery, metadataTableName, expectedReadsColumnAliases: true);

        // The query of the earlier versions selects from the table. The name ends before " SET FMTONLY OFF", and the query
        // must not declare another table in OBJECT_ID.
        if (!name.Contains("FMTONLY", StringComparison.OrdinalIgnoreCase) && !name.Contains("OBJECT_ID", StringComparison.OrdinalIgnoreCase))
        {
            var fmtOnlyQuery = $"select @@trancount; SET FMTONLY ON select * from {name} SET FMTONLY OFF exec ..sp_tablecollations_100 N'{name.Replace("'", "''", StringComparison.Ordinal)}'";
            CheckMetadataQuery(fmtOnlyQuery, metadataTableName, expectedReadsColumnAliases: false);
        }

        static void CheckMetadataQuery(string query, IReadOnlyList<string> expectedTableName, bool expectedReadsColumnAliases)
        {
            FuzzAssert.True(TdsBulkCopyCommandParser.TryParseMetadataQuery(query, out var tableName, out var readsColumnAliases), $"The formatted query {FuzzAssert.Format(query)} must be recognized");
            FuzzAssert.True(expectedTableName.SequenceEqual(tableName), $"The formatted query {FuzzAssert.Format(query)} must have the same table name");
            FuzzAssert.Equal(expectedReadsColumnAliases, readsColumnAliases, $"Whether the formatted query {FuzzAssert.Format(query)} reads the column aliases");
        }
    }

    [GeneratedRegex(@"OBJECT_ID\('(?<name>(?:[^']|'')+)'\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: -1)]
    private static partial Regex ObjectIdRegex();

    [GeneratedRegex(@"SET FMTONLY ON\s+select \* from (?<name>.+?)\s+SET FMTONLY OFF", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.Singleline, matchTimeoutMilliseconds: -1)]
    private static partial Regex FmtOnlySelectRegex();

    /// <summary>Checks a name of at most four parts, the last one not empty, each of which is in the text, quoted or not.</summary>
    private static void CheckTableName(string text, IReadOnlyList<string> tableName)
    {
        FuzzAssert.True(tableName.Count is >= 1 and <= 4, $"A table name must have from 1 to 4 parts, not {tableName.Count}");
        FuzzAssert.True(tableName[^1].Length > 0, "The table name must not be empty");
        foreach (var part in tableName)
        {
            // In a string literal, such as OBJECT_ID('…'), a quote is doubled
            var isInText = false;
            foreach (var candidate in (string[])[part, part.Replace("'", "''", StringComparison.Ordinal)])
            {
                isInText |= text.Contains(candidate, StringComparison.Ordinal)
                    || text.Contains(QuoteName(candidate, '[', ']'), StringComparison.Ordinal)
                    || text.Contains(QuoteName(candidate, '"', '"'), StringComparison.Ordinal);
            }

            FuzzAssert.True(isInText, $"The part {FuzzAssert.Format(part)} of the table name must come from the text");
        }
    }

    private static string FormatTableName(IReadOnlyList<string> tableName) => string.Join('.', tableName.Select(part => QuoteName(part, '[', ']')));

    private static string QuoteName(string name, char open, char close) => open + name.Replace(close.ToString(), new string(close, 2), StringComparison.Ordinal) + close;

    /// <summary>
    /// Checks the requests of a bulk copy that the connection answered: the metadata query gets the columns of the table,
    /// <c>insert bulk</c> gets an empty response, and the BULK LOAD message that follows reaches the bulk load handler, whose
    /// row count is the one of the DONE token. A BULK LOAD message that does not follow <c>insert bulk</c>, or whose data the
    /// parser rejects, gets error 4804.
    /// </summary>
    private sealed class BulkCopyChecker(TdsClientProtocol protocol, BulkLoadRecorder recorder)
    {
        private (IReadOnlyList<string> TableName, IReadOnlyList<string> Options)? _pendingBulkLoad;
        private int _tableIndex;
        private int _loadIndex;

        /// <summary>Any message between an insert bulk statement and its rows cancels the statement.</summary>
        public void OnOtherMessage() => _pendingBulkLoad = null;

        /// <summary>Checks the response of a SQL batch that is a statement of a bulk copy.</summary>
        public void CheckSqlBatch(byte[] payload, byte[] response)
        {
            _pendingBulkLoad = null;
            var commandText = TdsQueryRequestParser.Parse(new TdsPacket { Type = TdsPacketType.SqlBatch, Payload = payload }, ConnectionId, RemoteEndPoint, userContext: null).CommandText;
            if (commandText is null)
                return;

            if (TdsBulkCopyCommandParser.TryParseInsertBulk(commandText, out var insertTableName, out var options))
            {
                _pendingBulkLoad = (insertTableName, options);
                FuzzAssert.True(response.Length == GetDoneLength(protocol) && response[0] == 0xFD, "An insert bulk statement must get a DONE token");
                return;
            }

            if (!TdsBulkCopyCommandParser.TryParseMetadataQuery(commandText, out var tableName, out var readsColumnAliases))
                return;

            FuzzAssert.True(_tableIndex < recorder.Tables.Count, "The metadata query must reach the bulk load table handler");
            CheckTableName(tableName, recorder.Tables[_tableIndex++]);
            var decoded = TdsWire.ReadTabularResult(response, protocol: protocol);
            FuzzAssert.Equal(0, decoded.Errors.Count, "The metadata query must not fail");
            FuzzAssert.Equal(readsColumnAliases ? 4 : 3, decoded.ResultSets.Count, "The metadata query must get @@TRANCOUNT, the columns, the collations, and the column aliases when it reads them");
            FuzzAssert.Equal(BulkLoadTableColumns.Length, decoded.ResultSets[1].Columns.Count, "The metadata query must get the columns of the table");
            FuzzAssert.Equal(BulkLoadTableColumns.Length, decoded.ResultSets[2].Rows.Count, "The metadata query must get the collation of each column");
        }

        public void CheckBulkLoad(byte[] payload, byte[] response)
        {
            var pendingBulkLoad = _pendingBulkLoad;
            _pendingBulkLoad = null;
            var parsed = TryParseBulkLoad(payload, protocol);
            if (pendingBulkLoad is null || parsed is null)
            {
                var decoded = TdsWire.ReadTabularResult(response, protocol: protocol);
                FuzzAssert.True(decoded.Errors is [(4804, _)], pendingBulkLoad is null ? "A BULK LOAD message that does not directly follow insert bulk must be rejected" : "Bulk load data the parser rejects must be rejected");
                return;
            }

            FuzzAssert.True(_loadIndex < recorder.Loads.Count, "The bulk load must reach the bulk load handler");
            var load = recorder.Loads[_loadIndex++];
            CheckTableName(pendingBulkLoad.Value.TableName, load);
            FuzzAssert.True(pendingBulkLoad.Value.Options.SequenceEqual(load.Options), "The bulk load handler must get the options of insert bulk");
            CheckSameBulkLoad(parsed.Value, (load.Columns, load.Rows), "The bulk load handler must get the rows of the message");

            // DONE with DONE_COUNT, in the layout of the TDS version of the client
            FuzzAssert.Equal(GetDoneLength(protocol), response.Length, "A bulk load must get a DONE token");
            FuzzAssert.Equal((byte)0xFD, response[0], "A bulk load must get a DONE token");
            FuzzAssert.Equal(DoneCount, BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(1)), "The DONE token of a bulk load must count the rows");
            var rowCount = protocol.IsTds72OrLater ? BinaryPrimitives.ReadUInt64LittleEndian(response.AsSpan(5)) : BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(5));
            FuzzAssert.Equal((ulong)load.Rows.Count, rowCount, "The DONE token must count the rows the bulk load handler got");
        }

        public void CheckAllHandled()
        {
            FuzzAssert.Equal(_tableIndex, recorder.Tables.Count, "The bulk load table handler must be called only for metadata queries");
            FuzzAssert.Equal(_loadIndex, recorder.Loads.Count, "The bulk load handler must be called only for bulk loads");
        }

        private static void CheckTableName(IReadOnlyList<string> tableName, TdsBulkLoadTableContext context) => CheckTableName(tableName, context.TableName, context.SchemaName, context.DatabaseName);

        private static void CheckTableName(IReadOnlyList<string> tableName, TdsBulkLoadContext context) => CheckTableName(tableName, context.TableName, context.SchemaName, context.DatabaseName);

        private static void CheckTableName(IReadOnlyList<string> tableName, string name, string? schema, string? database)
        {
            FuzzAssert.Equal(tableName[^1], name, "The handler must get the name of the table");
            FuzzAssert.Equal(tableName.Count >= 2 && tableName[^2].Length > 0 ? tableName[^2] : null, schema, "The handler must get the schema of the table");
            FuzzAssert.Equal(tableName.Count >= 3 && tableName[^3].Length > 0 ? tableName[^3] : null, database, "The handler must get the database of the table");
        }
    }

    /// <summary>Records the calls to the bulk load handlers of a connection.</summary>
    private sealed class BulkLoadRecorder
    {
        public List<TdsBulkLoadTableContext> Tables { get; } = [];

        public List<TdsBulkLoadContext> Loads { get; } = [];

        public TdsBulkLoadHandler CreateHandler() => new()
        {
            GetTableColumns = (context, cancellationToken) =>
            {
                FuzzAssert.Equal(ConnectionId, context.ConnectionId, "The bulk load table handler must get the identifier of the connection");
                Tables.Add(context);
                return ValueTask.FromResult<IReadOnlyList<TdsColumn>?>(BulkLoadTableColumns);
            },
            LoadRows = (context, cancellationToken) =>
            {
                FuzzAssert.Equal(ConnectionId, context.ConnectionId, "The bulk load handler must get the identifier of the connection");
                CheckBulkLoad((context.Columns, context.Rows));
                Loads.Add(context);
                return ValueTask.FromResult(TdsBulkLoadResult.Success());
            },
        };
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBulkLoadSeeds()
    {
        yield return Seed("sqlclient", Convert.FromHexString(SqlClientBulkLoad));

        yield return Seed("sqlclient-types", Convert.FromHexString(SqlClientBulkLoadTypes));
        yield return Seed("done", [0xFD]);
        yield return Seed("no-column", [0x81, 0x00, 0x00, 0xFD, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        yield return Seed("rows-without-column", [0x81, 0x00, 0x00, 0xD1, 0xD1, 0xFD]);
        yield return Seed("row-without-metadata", [0xD1, 0xFD]);
        yield return Seed("without-done", [0x81, 0x00, 0x00]);
        yield return Seed("fixed-types", [0x81, 0x0B, 0x00,
            .. BulkColumn(0x30), .. BulkColumn(0x34), .. BulkColumn(0x38), .. BulkColumn(0x7F), .. BulkColumn(0x32), .. BulkColumn(0x3B), .. BulkColumn(0x3E), .. BulkColumn(0x7A), .. BulkColumn(0x3C), .. BulkColumn(0x3A), .. BulkColumn(0x3D),
            0xD1, 0xFF, 0x01, 0x80, 0x01, 0x00, 0x00, 0x80, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F, 0x01, 0x00, 0x00, 0xC0, 0x3F, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xF0, 0xBF,
            0x10, 0x27, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x27, 0x00, 0x00, 0x01, 0x00, 0x3C, 0x00, 0xAD, 0x8E, 0x00, 0x00, 0x5F, 0x8F, 0x32, 0x00, 0xFD]);
        yield return Seed("nullable-types", [0x81, 0x09, 0x00,
            .. BulkColumn(0x26, 0x04), .. BulkColumn(0x68, 0x01), .. BulkColumn(0x6D, 0x04), .. BulkColumn(0x6E, 0x04), .. BulkColumn(0x6F, 0x04), .. BulkColumn(0x24, 0x10), .. BulkColumn(0x28), .. BulkColumn(0x29, 0x03), .. BulkColumn(0x2B, 0x00),
            0xD1, 0x04, 0x01, 0x00, 0x00, 0x00, 0x01, 0x01, 0x04, 0x00, 0x00, 0x80, 0x3F, 0x04, 0x10, 0x27, 0x00, 0x00, 0x04, 0x01, 0x00, 0x3C, 0x00, 0x10, .. new byte[16], 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0xD1, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFD]);
        yield return Seed("variable-types", [0x81, 0x04, 0x00,
            .. BulkColumn(0xA5, 0x03, 0x00), .. BulkColumn(0xAD, 0x40, 0x1F), .. BulkColumn(0xA7, [0x0A, 0x00, .. TdsWire.DefaultCollation]), .. BulkColumn(0xEF, [0x0A, 0x00, .. TdsWire.DefaultCollation]),
            0xD1, 0x02, 0x00, 0x01, 0x02, 0xFF, 0xFF, 0x03, 0x00, 0x61, 0x62, 0x63, 0x02, 0x00, 0x61, 0x00, 0xFD]);
        yield return Seed("plp-types", [0x81, 0x03, 0x00, .. BulkColumn(0xF1, 0x00), .. BulkColumn(0xF4), .. BulkColumn(0xA5, 0xFF, 0xFF),
            0xD1, .. PlpValue("<a/>"u8), .. PlpValue("{}"u8), .. PlpValue([1, 2, 3]),
            0xD1, .. Enumerable.Repeat((byte)0xFF, 8), 0xFE, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00, .. new byte[8], 0x00, 0x00, 0x00, 0x00, 0xFD]);
        yield return Seed("decimal-too-large", [0x81, 0x01, 0x00, .. BulkColumn(0x6C, 0x11, 0x26, 0x00), 0xD1, 0x11, 0x01, .. Enumerable.Repeat((byte)0xFF, 16), 0xFD]);
        yield return Seed("datetime-out-of-range", [0x81, 0x01, 0x00, .. BulkColumn(0x6F, 0x08), 0xD1, 0x08, 0xFF, 0xFF, 0xFF, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFD]);
        yield return Seed("invalid-int-length", [0x81, 0x01, 0x00, .. BulkColumn(0x26, 0x03), 0xFD]);
        yield return Seed("xml-schema-collection", [0x81, 0x01, 0x00, .. BulkColumn(0xF1, 0x01), 0xFD]);
        yield return Seed("unsupported-type", [0x81, 0x01, 0x00, .. BulkColumn(0x63), 0xFD]);
        yield return Seed("plp-chunk-too-long", [0x81, 0x01, 0x00, .. BulkColumn(0xA5, 0xFF, 0xFF), 0xD1, 0xFE, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFD]);
        yield return Seed("two-column-metadata", [0x81, 0x00, 0x00, 0x81, 0x00, 0x00, 0xFD]);

        // The serializer inputs describe the result sets of the round trip
        foreach (var seed in GetResponseSerializerSeeds())
        {
            yield return seed with { Name = "result-" + seed.Name };
        }

        static byte[] BulkColumn(byte type, params byte[] typeInfo) => [0x00, 0x00, 0x00, 0x00, 0x01, 0x00, type, .. typeInfo, 0x01, (byte)'c', 0x00];

        static byte[] PlpValue(ReadOnlySpan<byte> value) => [.. BitConverter.GetBytes((ulong)value.Length), .. BitConverter.GetBytes(value.Length), .. value, 0x00, 0x00, 0x00, 0x00];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBulkCopyCommandSeeds()
    {
        yield return FuzzSeed.FromText("sqlclient-metadata-query", SqlClientMetadataQuery);
        yield return FuzzSeed.FromText("sqlclient-metadata-query-database", SqlClientMetadataQuery.Replace("'[sales].[Order Lines]'", "'[db]..[Odd]]Name]'", StringComparison.Ordinal));
        yield return FuzzSeed.FromText("sqlclient-insert-bulk", SqlClientInsertBulk);
        yield return FuzzSeed.FromText("sqlclient-insert-bulk-database", "insert bulk [db]..[Odd]]Name] ([Id] Int, [Short] NVarChar(5) COLLATE SQL_Latin1_General_CP1_CI_AS, [Old] DateTime, [Price] Money, [Day] Date, [Clock] Time(7), [Doc] Xml, [Tiny] TinyInt, [Small] SmallInt, [Real] Real, [Json] json) with (CHECK_CONSTRAINTS, FIRE_TRIGGERS)");
        yield return FuzzSeed.FromText("insert-bulk-without-options", "insert bulk Orders ([Id] Int)");
        yield return FuzzSeed.FromText("insert-bulk-quoted", "INSERT BULK \"a\"\"b\".[c.d] ([x] int) WITH (ORDER([Id] ASC), ROWS_PER_BATCH = 10, '(,)')");
        yield return FuzzSeed.FromText("insert-bulk-four-parts", "insert bulk server.db.dbo.Orders ([Id] Int) with ()");
        yield return FuzzSeed.FromText("insert-bulk-five-parts", "insert bulk a.b.c.d.e ([Id] Int)");
        yield return FuzzSeed.FromText("insert-bulk-unterminated", "insert bulk [Orders ([Id] Int)");
        yield return FuzzSeed.FromText("insert-bulk-trailing-text", "insert bulk Orders ([Id] Int) with (TABLOCK) x");
        yield return FuzzSeed.FromText("fmtonly-query", "select @@trancount; SET FMTONLY ON select * from [dbo].[Orders] SET FMTONLY OFF exec ..sp_tablecollations_100 N'[dbo].[Orders]'");
        yield return FuzzSeed.FromText("fmtonly-query-unquoted", "select @@trancount; SET FMTONLY ON select * from db..Orders SET FMTONLY OFF exec db..sp_tablecollations_100 N'.[Orders]'");
        yield return FuzzSeed.FromText("object-id-query-quote", "select @@trancount; DECLARE @Object_ID INT = OBJECT_ID('[O''Brien]'); SET FMTONLY ON; SET FMTONLY OFF; DROP TABLE #Column_Aliases");
        yield return FuzzSeed.FromText("not-a-metadata-query", "select @@trancount; select * from Orders");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBulkCopyMessagesSeeds()
    {
        // The requests SqlBulkCopy sends: the metadata query, insert bulk, and the rows
        var metadataQuery = TdsWire.SqlBatchPayload(SqlClientMetadataQuery);
        var insertBulk = TdsWire.SqlBatchPayload(SqlClientInsertBulk);
        var bulkLoad = Convert.FromHexString(SqlClientBulkLoad);
        for (var version = 0; version < ClientTdsVersions.Length; version++)
        {
            var optionsByte = (byte)(3 + (version * PacketSizes.Length * ClientPacketSizes.Length * 2));
            var name = $"bulk-copy-tds-{ClientTdsVersions[version]:x8}";
            yield return Seed(name, CreateMessagesInput(optionsByte, (0x00, null, metadataQuery), (0x00, null, insertBulk), (0x03, TdsWire.BulkLoad, bulkLoad)));
            yield return Seed($"{name}-split", CreateMessagesInput(optionsByte, (0x08, null, insertBulk), (0x0B, TdsWire.BulkLoad, bulkLoad), (0x03, TdsWire.BulkLoad, bulkLoad)));
        }

        // A client of TDS 7.1 sends a 2-byte user type and a 4-byte row count
        byte[] tds71BulkLoad = [0x81, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x38, 0x02, (byte)'I', 0x00, (byte)'d', 0x00, 0xD1, 0x2A, 0x00, 0x00, 0x00, 0xFD, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        yield return Seed("bulk-copy-tds71-layout", CreateMessagesInput((byte)(3 + (PacketSizes.Length * ClientPacketSizes.Length * 2)), (0x00, null, TdsWire.SqlBatchPayload("insert bulk [dbo].[T] ([Id] Int)", withAllHeaders: false)), (0x03, TdsWire.BulkLoad, tds71BulkLoad)));

        yield return Seed("bulk-load-without-insert-bulk", CreateMessagesInput(3, (0x03, TdsWire.BulkLoad, [0xFD, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])));
        yield return Seed("bulk-load-invalid", CreateMessagesInput(3, (0x00, null, TdsWire.SqlBatchPayload("insert bulk Orders ([Id] Int)")), (0x03, TdsWire.BulkLoad, [0x81, 0x01, 0x00])));
        yield return Seed("bulk-load-attention", CreateMessagesInput(3, (0x00, null, TdsWire.SqlBatchPayload("insert bulk db..Orders ([Id] Int) with (TABLOCK)")), (0x83, TdsWire.BulkLoad, bulkLoad)));
        yield return Seed("fmtonly-query", CreateMessagesInput(3, (0x00, null, TdsWire.SqlBatchPayload("select @@trancount; SET FMTONLY ON select * from [dbo].[Orders] SET FMTONLY OFF exec ..sp_tablecollations_100 N'[dbo].[Orders]'"))));
    }
}
