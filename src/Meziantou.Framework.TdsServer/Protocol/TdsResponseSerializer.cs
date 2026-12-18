using System.Buffers;
using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.Tds.Handler;

namespace Meziantou.Framework.Tds.Protocol;

internal static class TdsResponseSerializer
{
    private const ushort MaxVariableColumnLength = 8000;
    private const ushort PartiallyLengthPrefixedMarker = 0xFFFF;
    private const byte TemporalScale = 7; // matches the resolution of DateTime/TimeSpan
    private const byte DecimalPrecision = 38;
    private const byte DecimalMaxLength = 17; // 1 sign byte + 16 magnitude bytes

    // DONE token status flags (MS-TDS 2.2.7.6). Errors use DONE_ERROR, as SQL Server does: SqlClient reads
    // DONE_SRVERROR as a severe error, appends "A severe error occurred on the current command" to the
    // message, and closes the connection.
    private const ushort DoneFinal = 0x0000;
    private const ushort DoneMore = 0x0001;
    private const ushort DoneError = 0x0002;
    private const ushort DoneCount = 0x0010;
    private const ushort DoneAttention = 0x0020;

    // DONE token types (MS-TDS 2.2.7.6-8). RPC responses end with DONEPROC, and the statements they run end with
    // DONEINPROC.
    private const byte DoneToken = 0xFD;
    private const byte DoneProcToken = 0xFE;
    private const byte DoneInProcToken = 0xFF;

    // The CurCmd of a DONE token. SqlClient ignores the row count of a SELECT for RecordsAffected, as SQL Server
    // sends it for every statement.
    private const ushort CurCmdNone = 0x00;
    private const ushort CurCmdSelect = 0xC1;

    // ENVCHANGE type of the packet size, and the value it replaces: the default packet size (MS-TDS 2.2.7.9)
    private const byte EnvChangePacketSize = 4;
    private const string DefaultPacketSize = "4096";

    // ENVCHANGE types of the transaction manager (MS-TDS 2.2.7.9).
    private const byte EnvChangeBeginTransaction = 8;
    private const byte EnvChangeCommitTransaction = 9;
    private const byte EnvChangeRollbackTransaction = 10;

    // FEATUREEXTACK (MS-TDS 2.2.7.11) and the JSONSUPPORT feature: the server acknowledges the highest version it supports
    private const byte FeatureExtAckToken = 0xAE;
    private const byte FeatureJsonSupport = 0x0D;
    private const byte FeatureTerminator = 0xFF;
    private const byte MaxJsonSupportVersion = 1;

    // A token's length field is 16 bits, so a message has to leave room for the rest of the token body.
    private const int MaxTokenMessageLength = 32000;

    /// <summary>The number of 1/300 seconds in a day, the unit of the time of a <c>datetime</c> value.</summary>
    private const long SqlDateTimeUnitsPerDay = 300 * 60 * 60 * 24;

    /// <summary>The days from 1900-01-01 to 1753-01-01, the first day of a <c>datetime</c> value.</summary>
    private const int SqlDateTimeMinDays = -53690;

    /// <summary>The days from 1900-01-01 to 9999-12-31, the last day of a <c>datetime</c> value.</summary>
    private const int SqlDateTimeMaxDays = 2958463;

    private static readonly UInt128 MaxDecimalMagnitude = ComputeMaxDecimalMagnitude();
    private static readonly DateTime SqlEpoch = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
    private static readonly byte[] DefaultCollation = [0x09, 0x04, 0xD0, 0x00, 0x34];

    // The code page of DefaultCollation (SQL_Latin1_General_CP1_CI_AS), which encodes char, varchar and text values.
    // As SQL Server does, a character it does not have becomes a similar one (best fit), or '?'.
    private static readonly Encoding DefaultCollationEncoding = TdsCollation.TryGetEncoding(DefaultCollation)!;

    /// <param name="jsonSupportVersion">The version of JSONSUPPORT that the client asks for, or 0 when it does not ask for it.</param>
    /// <param name="protocol">The protocol negotiated with the client.</param>
    public static byte[] CreateLoginSuccess(TdsAuthenticationResult authenticationResult, string programName, Version serverVersion, int packetSize, byte jsonSupportVersion, TdsClientProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(authenticationResult);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);

        // The tokens follow the order of SQL Server: the database and the collation, LOGINACK, FEATUREEXTACK, and the packet size.
        // Some clients and proxies depend on it, such as TDSProxy, which skips more bytes after LOGINACK than the
        // token has, as many as the characters of the program name. With SQL Server, it skips the packet size and
        // lands on DONE.
        if (!string.IsNullOrEmpty(authenticationResult.Database))
        {
            WriteEnvironmentChangeToken(writer, environmentType: 1, authenticationResult.Database, oldValue: string.Empty);
        }

        WriteCollationEnvironmentChangeToken(writer, DefaultCollation);
        WriteLoginAckToken(writer, programName, serverVersion, protocol.TdsVersion);
        if (jsonSupportVersion > 0)
        {
            WriteFeatureExtAckToken(writer, Math.Min(jsonSupportVersion, MaxJsonSupportVersion));
        }

        WriteEnvironmentChangeToken(writer, EnvChangePacketSize, packetSize.ToString(CultureInfo.InvariantCulture), oldValue: DefaultPacketSize);
        WriteDoneToken(writer, protocol, status: DoneFinal, rowCount: 0);
        writer.Flush();
        return stream.ToArray();
    }

    public static byte[] CreateLoginError(TdsAuthenticationResult authenticationResult, TdsClientProtocol protocol)
    {
        ArgumentNullException.ThrowIfNull(authenticationResult);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);

        WriteErrorToken(
            writer,
            protocol,
            authenticationResult.ErrorNumber,
            authenticationResult.ErrorState,
            authenticationResult.ErrorClass,
            authenticationResult.ErrorMessage ?? "Login failed");

        WriteDoneToken(writer, protocol, status: DoneError, rowCount: 0);
        writer.Flush();
        return stream.ToArray();
    }

    /// <param name="protocol">The protocol negotiated with the client, or <see cref="TdsClientProtocol.Latest"/> before its login is read.</param>
    public static byte[] CreateProtocolError(uint errorNumber, string message, TdsClientProtocol protocol)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);

        WriteErrorToken(writer, protocol, errorNumber, state: 1, @class: 16, message);
        WriteDoneToken(writer, protocol, status: DoneError, rowCount: 0);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Creates the whole response of a query.</summary>
    /// <param name="result">The result, without streamed rows or result sets.</param>
    /// <param name="payloadSizePerPacket">The number of payload bytes each TDS packet can carry.</param>
    /// <param name="protocol">The protocol negotiated with the client.</param>
    /// <param name="isRpc">Whether the request is an RPC.</param>
    /// <param name="rowEnds">
    /// When not <see langword="null"/>, receives positions in the response that follow a row, at least a packet apart, where
    /// the response can be interrupted.
    /// </param>
    /// <param name="requestParameters">The parameters of the RPC request, which give the ordinals of the output parameters.</param>
    public static byte[] CreateQueryResponse(TdsQueryResult result, int payloadSizePerPacket, TdsClientProtocol protocol, bool isRpc = false, List<int>? rowEnds = null, IReadOnlyList<TdsQueryParameter>? requestParameters = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);

        if (result.Error is not null)
        {
            WriteError(writer, result.Error, protocol);
            writer.Flush();
            return stream.ToArray();
        }

        WriteInfoMessages(writer, result, protocol);

        var lastRowEnd = 0L;
        for (var i = 0; i < result.ResultSets.Count; i++)
        {
            var resultSet = result.ResultSets[i];
            var columns = GetColumns(resultSet, protocol);
            WriteColumnMetadata(writer, columns, protocol);
            foreach (var row in resultSet.Rows)
            {
                WriteRow(writer, columns, row, payloadSizePerPacket);
                if (rowEnds is not null && stream.Position - lastRowEnd >= payloadSizePerPacket)
                {
                    lastRowEnd = stream.Position;
                    rowEnds.Add((int)lastRowEnd);
                }
            }

            WriteResultSetDone(writer, result, hasNextResultSet: i + 1 < result.ResultSets.Count, (ulong)resultSet.Rows.Count, isRpc, protocol);
        }

        WriteTrailer(writer, result, hasResultSets: result.ResultSets.Count > 0, payloadSizePerPacket, protocol, isRpc, requestParameters);
        writer.Flush();
        return stream.ToArray();
    }

    public static void WriteInfoMessages(BinaryWriter writer, TdsQueryResult result, TdsClientProtocol protocol)
    {
        foreach (var message in result.InfoMessages)
        {
            WriteInfoToken(writer, protocol, message);
        }
    }

    /// <summary>Writes the tokens that end a response with an error.</summary>
    public static void WriteError(BinaryWriter writer, TdsQueryError error, TdsClientProtocol protocol)
    {
        WriteErrorToken(writer, protocol, error.Number, error.State, error.Class, error.Message);
        WriteDoneToken(writer, protocol, status: DoneError, rowCount: 0);
    }

    /// <summary>Writes the token that acknowledges an attention, and ends the response it interrupts.</summary>
    public static void WriteAttentionAcknowledgment(BinaryWriter writer, TdsClientProtocol protocol)
    {
        WriteDoneToken(writer, protocol, status: DoneAttention, rowCount: 0);
    }

    /// <summary>Gets the columns of a result set and how their values are sent, which depends on the rows unless they are streamed.</summary>
    /// <param name="protocol">The protocol negotiated with the client, which determines the types it can read.</param>
    public static EncodedColumn[] GetColumns(TdsResultSet resultSet, TdsClientProtocol protocol)
    {
        if (resultSet.StreamedRows is not null && resultSet.Rows.Count > 0)
        {
            throw new InvalidOperationException($"A result set cannot have both {nameof(TdsResultSet.Rows)} and {nameof(TdsResultSet.StreamedRows)}.");
        }

        var result = new EncodedColumn[resultSet.Columns.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var columnIndex = i;
            var column = resultSet.Columns[i];
            var values = resultSet.StreamedRows is null ? resultSet.Rows.Select(row => columnIndex < row.Count ? row[columnIndex] : null) : null;
            result[i] = new EncodedColumn(column, GetColumnEncoding(column, values, protocol));
        }

        return result;
    }

    public static void WriteColumnMetadata(BinaryWriter writer, EncodedColumn[] columns, TdsClientProtocol protocol)
    {
        writer.Write((byte)0x81);
        writer.Write((ushort)columns.Length);
        foreach (var (column, encoding) in columns)
        {
            WriteUserType(writer, protocol);

            // fNullable, and fCaseSen for xml, as SQL Server sends it
            var flags = (ushort)((column.IsNullable ? 0x0001 : 0x0000) | (column.ColumnType is TdsColumnType.Xml ? 0x0002 : 0x0000));
            writer.Write(flags);
            WriteTypeInfo(writer, column, encoding);
            if (encoding.LegacyType is not LegacyType.None and not LegacyType.NVarChar)
            {
                // TableName, for text, ntext and image: a US_VARCHAR, after the number of parts of the name since TDS 7.2,
                // which is at least 1 (MS-TDS 2.2.7.4). The column belongs to no table, so the name is empty.
                if (protocol.IsTds72OrLater)
                {
                    writer.Write((byte)1);
                }

                writer.Write((ushort)0);
            }

            WriteBVarChar(writer, column.Name);
        }
    }

    /// <summary>Writes a row. The position of the stream is relative to the start of a packet.</summary>
    public static void WriteRow(BinaryWriter writer, EncodedColumn[] columns, IReadOnlyList<object?> values, int payloadSizePerPacket)
    {
        writer.Write((byte)0xD1);
        for (var i = 0; i < columns.Length; i++)
        {
            var value = i < values.Count ? values[i] : null;
            WriteColumnValue(writer, columns[i].Column, columns[i].Encoding, payloadSizePerPacket, value);
        }
    }

    /// <summary>Writes the token that ends a result set.</summary>
    /// <param name="hasNextResultSet">Whether another result set follows this one.</param>
    public static void WriteResultSetDone(BinaryWriter writer, TdsQueryResult result, bool hasNextResultSet, ulong rowCount, bool isRpc, TdsClientProtocol protocol)
    {
        var hasMoreResults = hasNextResultSet || HasTrailer(result, hasResultSets: true, isRpc);
        var status = (ushort)((hasMoreResults ? DoneMore : DoneFinal) | DoneCount);
        WriteDoneToken(writer, protocol, isRpc ? DoneInProcToken : DoneToken, status, CurCmdSelect, rowCount);
    }

    /// <summary>Writes what follows the result sets, if anything: the return value, the output parameters and the row count.</summary>
    /// <param name="hasResultSets">Whether the response has at least one result set.</param>
    /// <param name="protocol">The protocol negotiated with the client.</param>
    /// <param name="requestParameters">The parameters of the RPC request, which give the ordinals of the output parameters.</param>
    public static void WriteTrailer(BinaryWriter writer, TdsQueryResult result, bool hasResultSets, int payloadSizePerPacket, TdsClientProtocol protocol, bool isRpc, IReadOnlyList<TdsQueryParameter>? requestParameters)
    {
        if (!HasTrailer(result, hasResultSets, isRpc))
        {
            return;
        }

        if (result.ReturnValue is { } returnValue)
        {
            writer.Write((byte)0x79); // RETURNSTATUS
            writer.Write(returnValue);
        }

        var ordinals = GetOutputParameterOrdinals(result.OutputParameters, requestParameters);
        for (var i = 0; i < result.OutputParameters.Count; i++)
        {
            WriteReturnValueToken(writer, result.OutputParameters[i], ordinals[i].Ordinal, ordinals[i].IsUnnamed, payloadSizePerPacket, protocol);
        }

        var status = result.RecordsAffected is not null ? DoneCount : DoneFinal;
        var rowCount = result.RecordsAffected is { } recordsAffected ? (ulong)Math.Max(recordsAffected, 0) : 0;
        WriteDoneToken(writer, protocol, isRpc ? DoneProcToken : DoneToken, status, CurCmdNone, rowCount);
    }

    /// <summary>
    /// Returns the ordinal of each output parameter: the position of its parameter in the RPC request, as SQL Server sends
    /// it. Some clients find the parameter by its ordinal, such as the SQL Server ODBC driver of Windows, whose parameters
    /// have no name. An output parameter is the request parameter of the same name, or else the next output parameter of
    /// the request that has none. Without one, the ordinal is the position in <see cref="TdsQueryResult.OutputParameters"/>.
    /// As SQL Server does, the output parameter of a request parameter that has no name has no name either.
    /// </summary>
    private static (ushort Ordinal, bool IsUnnamed)[] GetOutputParameterOrdinals(Collection<TdsOutputParameter> outputParameters, IReadOnlyList<TdsQueryParameter>? requestParameters)
    {
        var ordinals = new (ushort Ordinal, bool IsUnnamed)[outputParameters.Count];
        var isUsed = new bool[requestParameters?.Count ?? 0];
        var unmatched = new List<int>();
        for (var i = 0; i < outputParameters.Count; i++)
        {
            var index = -1;
            for (var j = 0; j < isUsed.Length && index < 0; j++)
            {
                if (!isUsed[j] && requestParameters![j].Name.Length > 0 && string.Equals(requestParameters[j].Name.TrimStart('@'), outputParameters[i].Name.TrimStart('@'), StringComparison.OrdinalIgnoreCase))
                {
                    index = j;
                }
            }

            if (index < 0)
            {
                unmatched.Add(i);
                continue;
            }

            isUsed[index] = true;
            ordinals[i] = ((ushort)index, false);
        }

        foreach (var i in unmatched)
        {
            var index = -1;
            for (var j = 0; j < isUsed.Length && index < 0; j++)
            {
                if (!isUsed[j] && requestParameters![j].IsOutput && requestParameters[j].Name.Length is 0)
                {
                    index = j;
                }
            }

            if (index >= 0)
            {
                isUsed[index] = true;
            }

            ordinals[i] = index >= 0 ? ((ushort)index, true) : ((ushort)i, false);
        }

        return ordinals;
    }

    /// <summary>
    /// Without a row count, output parameters or a return value, the DONE token of the last result set ends the response.
    /// Otherwise, they follow the result sets and a final DONE token carries the row count.
    /// </summary>
    private static bool HasTrailer(TdsQueryResult result, bool hasResultSets, bool isRpc)
    {
        return isRpc
            || result.RecordsAffected is not null
            || result.ReturnValue is not null
            || result.OutputParameters.Count > 0
            || !hasResultSets;
    }

    /// <summary>Creates the response of a transaction manager request.</summary>
    /// <param name="endedTransactionId">The transaction the request committed or rolled back, if any.</param>
    /// <param name="committed">Whether <paramref name="endedTransactionId"/> was committed rather than rolled back.</param>
    /// <param name="begunTransactionId">The transaction the request began, if any.</param>
    /// <param name="error">The error that ends the request, if any.</param>
    public static byte[] CreateTransactionResponse(long? endedTransactionId, bool committed, long? begunTransactionId, TdsClientProtocol protocol, TdsQueryError? error = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);

        if (endedTransactionId is { } endedId)
        {
            var environmentType = committed ? EnvChangeCommitTransaction : EnvChangeRollbackTransaction;
            WriteTransactionEnvironmentChangeToken(writer, environmentType, newValue: null, oldValue: endedId);
        }

        if (begunTransactionId is { } begunId)
        {
            WriteTransactionEnvironmentChangeToken(writer, EnvChangeBeginTransaction, newValue: begunId, oldValue: null);
        }

        if (error is not null)
        {
            WriteErrorToken(writer, protocol, error.Number, error.State, error.Class, error.Message);
            WriteDoneToken(writer, protocol, status: DoneError, rowCount: 0);
        }
        else
        {
            WriteDoneToken(writer, protocol, status: DoneFinal, rowCount: 0);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteTransactionEnvironmentChangeToken(BinaryWriter writer, byte environmentType, long? newValue, long? oldValue)
    {
        using var bodyStream = new MemoryStream();
        using var bodyWriter = new BinaryWriter(bodyStream, Encoding.Unicode, leaveOpen: true);
        bodyWriter.Write(environmentType);
        WriteTransactionDescriptor(bodyWriter, newValue);
        WriteTransactionDescriptor(bodyWriter, oldValue);
        bodyWriter.Flush();

        WriteToken(writer, token: 0xE3, bodyStream);

        static void WriteTransactionDescriptor(BinaryWriter writer, long? value)
        {
            if (value is { } descriptor)
            {
                writer.Write((byte)sizeof(long));
                writer.Write(descriptor);
            }
            else
            {
                writer.Write((byte)0);
            }
        }
    }

    private static void WriteReturnValueToken(BinaryWriter writer, TdsOutputParameter parameter, ushort ordinal, bool isUnnamed, int payloadSizePerPacket, TdsClientProtocol protocol)
    {
        var name = parameter.Name.StartsWith('@', StringComparison.Ordinal) ? parameter.Name : "@" + parameter.Name;
        var value = parameter.Value is DBNull ? null : parameter.Value;

        // Output parameters are always nullable, so they use the nullable variants of the types. SQL Server has no text and
        // ntext output parameters: the types that replace them are sent instead.
        var type = parameter.Type switch
        {
            TdsColumnType.Text => TdsColumnType.VarChar,
            TdsColumnType.NText => TdsColumnType.NVarChar,
            _ => parameter.Type,
        };
        var column = new TdsColumn(name, type, isNullable: true);
        var encoding = GetColumnEncoding(column, value is null ? [] : [value], protocol);

        writer.Write((byte)0xAC); // RETURNVALUE
        if (protocol.IsTds72OrLater)
        {
            writer.Write(ordinal);
            WriteBody(writer);
            return;
        }

        // Before TDS 7.2, the token starts with the length of what follows instead of the ordinal. The SQL Server ODBC
        // driver of Windows reports "Unknown token received from SQL Server" when it is not.
        using var stream = new MemoryStream();
        using (var bodyWriter = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true))
        {
            WriteBody(bodyWriter);
        }

        writer.Write(checked((ushort)stream.Length));
        writer.Write(stream.GetBuffer(), 0, (int)stream.Length);

        void WriteBody(BinaryWriter writer)
        {
            // As SQL Server does, the output parameter of a request parameter that has no name has no name either.
            WriteBVarChar(writer, isUnnamed ? "" : name);
            writer.Write((byte)0x01); // fByRefValue: output parameter
            WriteUserType(writer, protocol);
            writer.Write((ushort)0x0001); // Flags: nullable
            WriteTypeInfo(writer, column, encoding);
            WriteColumnValue(writer, column, encoding, payloadSizePerPacket, value);
        }
    }

    public static byte[] CreateAttentionResponse(TdsClientProtocol protocol)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);

        WriteAttentionAcknowledgment(writer, protocol);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// Determines whether the values of a column must be sent partially-length-prefixed, because at least one of them
    /// exceeds what a fixed-length column can carry, and the scale of decimals. Short columns keep the cheaper 2-byte
    /// framing. When <paramref name="values"/> is <see langword="null"/>, the values are not known yet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A client that did not negotiate JSONSUPPORT cannot read the json type (0xF4), so JSON is sent as nvarchar(max), as
    /// SQL Server does.
    /// </para>
    /// <para>
    /// As SQL Server does for a client of an older TDS version, the date, time, datetime2 and datetimeoffset types of TDS
    /// 7.3 are sent as nvarchar before TDS 7.3, and the max types and xml as text, ntext and image before TDS 7.2.
    /// </para>
    /// </remarks>
    private static ColumnEncoding GetColumnEncoding(TdsColumn column, IEnumerable<object?>? values, TdsClientProtocol protocol)
    {
        if (!protocol.IsTds73OrLater && GetLegacyTemporalFormat(column.ColumnType) is { } format)
        {
            return new ColumnEncoding(UsePartialLength: false, Scale: 0, (ushort)(format.Length * sizeof(char)), LegacyType: LegacyType.NVarChar);
        }

        if (column.ColumnType is TdsColumnType.Text or TdsColumnType.NText)
        {
            return new ColumnEncoding(UsePartialLength: false, Scale: 0, DeclaredLength: 0, LegacyType: column.ColumnType is TdsColumnType.Text ? LegacyType.Text : LegacyType.NText);
        }

        var encoding = GetColumnEncoding(column, values, protocol.IsJsonSupported);
        if (!protocol.IsTds72OrLater && (encoding.UsePartialLength || column.ColumnType is TdsColumnType.Xml))
        {
            var legacyType = column.ColumnType switch
            {
                TdsColumnType.Binary => LegacyType.Image,
                TdsColumnType.VarChar => LegacyType.Text,
                _ => LegacyType.NText,
            };

            return encoding with { UsePartialLength = false, LegacyType = legacyType };
        }

        return encoding;
    }

    /// <summary>
    /// Returns the format of the text that replaces a type of TDS 7.3 for an older client, the format of SQL Server, and
    /// the length of the text, or <see langword="null"/> when the type is not one of them.
    /// </summary>
    private static (string Format, int Length)? GetLegacyTemporalFormat(TdsColumnType columnType)
    {
        return columnType switch
        {
            TdsColumnType.Date => ("yyyy-MM-dd", 10),
            TdsColumnType.Time => (@"hh\:mm\:ss\.fffffff", 16),
            TdsColumnType.DateTime2 => ("yyyy-MM-dd HH:mm:ss.fffffff", 27),
            TdsColumnType.DateTimeOffset => ("yyyy-MM-dd HH:mm:ss.fffffff zzz", 34),
            _ => null,
        };
    }

    private static string FormatLegacyTemporal(object value, TdsColumnType columnType)
    {
        var format = GetLegacyTemporalFormat(columnType)!.Value.Format;
        return columnType switch
        {
            TdsColumnType.Time => ToTimeSpan(value).ToString(format, CultureInfo.InvariantCulture),
            TdsColumnType.DateTimeOffset => ToDateTimeOffset(value).ToString(format, CultureInfo.InvariantCulture),
            _ => ToDateTime(value).ToString(format, CultureInfo.InvariantCulture),
        };
    }

    private static ColumnEncoding GetColumnEncoding(TdsColumn column, IEnumerable<object?>? values, bool isJsonSupported)
    {
        if (column.ColumnType is TdsColumnType.Json && !isJsonSupported)
        {
            return new ColumnEncoding(UsePartialLength: true, Scale: 0, PartiallyLengthPrefixedMarker, IsJsonSentAsText: true);
        }

        if (column.ColumnType is TdsColumnType.Decimal)
        {
            var scale = column.Scale ?? (values is not null ? GetDecimalScale(values) : throw new InvalidOperationException($"The decimal column '{column.Name}' of a streamed result set needs a scale. Set {nameof(TdsColumn)}.{nameof(TdsColumn.Scale)}."));
            return new ColumnEncoding(UsePartialLength: false, scale, MaxVariableColumnLength);
        }

        if (column.ColumnType is TdsColumnType.Char or TdsColumnType.NChar)
        {
            if (column.MaxLength is { } fixedLength)
            {
                return new ColumnEncoding(UsePartialLength: false, Scale: 0, GetDeclaredLength(column.ColumnType, fixedLength));
            }

            if (values is null)
            {
                throw new InvalidOperationException($"The {(column.ColumnType is TdsColumnType.Char ? "char" : "nchar")} column '{column.Name}' of a streamed result set needs a length. Set {nameof(TdsColumn)}.{nameof(TdsColumn.MaxLength)}.");
            }

            return new ColumnEncoding(UsePartialLength: false, Scale: 0, GetFixedTextLength(column, values));
        }

        if (UsesTextEncoding(column.ColumnType) || column.ColumnType is TdsColumnType.Binary)
        {
            if (column.MaxLength is { } maxLength)
            {
                return new ColumnEncoding(UsePartialLength: false, Scale: 0, GetDeclaredLength(column.ColumnType, maxLength));
            }

            if (values is null || values.Any(value => ExceedsFixedColumnLength(column, value)))
            {
                return new ColumnEncoding(UsePartialLength: true, Scale: 0, PartiallyLengthPrefixedMarker);
            }
        }

        return new ColumnEncoding(UsePartialLength: false, Scale: 0, MaxVariableColumnLength);
    }

    /// <summary>Converts the <see cref="TdsColumn.MaxLength"/> of a column, in characters or in bytes, to the length declared on the wire, in bytes.</summary>
    private static ushort GetDeclaredLength(TdsColumnType columnType, int maxLength)
    {
        return (ushort)(columnType is TdsColumnType.Binary or TdsColumnType.VarChar or TdsColumnType.Char ? maxLength : maxLength * sizeof(char));
    }

    /// <summary>
    /// Returns the length of a char or nchar column that does not declare one, in bytes: the length of the longest value,
    /// and at least one character, as SQL Server does not have char(0).
    /// </summary>
    private static ushort GetFixedTextLength(TdsColumn column, IEnumerable<object?> values)
    {
        var textEncoding = GetTextEncoding(column.ColumnType);
        var length = column.ColumnType is TdsColumnType.NChar ? sizeof(char) : 1;
        foreach (var value in values)
        {
            if (value is not null)
            {
                length = Math.Max(length, textEncoding.GetByteCount(ConvertToSqlText(value, column.ColumnType)));
            }
        }

        if (length > MaxVariableColumnLength)
        {
            throw new InvalidOperationException($"A value of the column '{column.Name}' is longer than the maximum length of a {(column.ColumnType is TdsColumnType.Char ? "char column (8000 bytes)" : "nchar column (4000 characters)")}.");
        }

        return (ushort)length;
    }

    /// <summary>Returns the encoding of the values of a column sent as text.</summary>
    private static Encoding GetTextEncoding(TdsColumnType columnType)
    {
        return columnType is TdsColumnType.VarChar or TdsColumnType.Char ? DefaultCollationEncoding : Encoding.Unicode;
    }

    /// <summary>
    /// A decimal column carries a single scale for every row, so use the largest scale present. .NET decimals
    /// track their own scale, and values are rescaled to the column's when written.
    /// </summary>
    private static byte GetDecimalScale(IEnumerable<object?> values)
    {
        byte scale = 0;
        foreach (var rawValue in values)
        {
            if (rawValue is null)
            {
                continue;
            }

            var value = Convert.ToDecimal(rawValue, CultureInfo.InvariantCulture);
            var valueScale = value.Scale;
            if (valueScale > scale)
            {
                scale = valueScale;
            }
        }

        return scale;
    }

    /// <summary>Gets a value indicating whether the column has no dedicated TDS type and is sent as text.</summary>
    private static bool UsesTextEncoding(TdsColumnType columnType)
    {
        return columnType is TdsColumnType.NVarChar
            or TdsColumnType.VarChar
            or TdsColumnType.Variant
            or TdsColumnType.UserDefined
            or TdsColumnType.Table;
    }

    private static bool ExceedsFixedColumnLength(TdsColumn column, object? value)
    {
        if (value is null)
        {
            return false;
        }

        if (column.ColumnType is TdsColumnType.Binary)
        {
            return value is byte[] bytes
                ? bytes.Length > MaxVariableColumnLength
                : Encoding.UTF8.GetByteCount(value.ToString() ?? string.Empty) > MaxVariableColumnLength;
        }

        return GetTextEncoding(column.ColumnType).GetByteCount(ConvertToSqlText(value, column.ColumnType)) > MaxVariableColumnLength;
    }

    private static void WriteLoginAckToken(BinaryWriter writer, string programName, Version serverVersion, uint tdsVersion)
    {
        using var bodyStream = new MemoryStream();
        using var bodyWriter = new BinaryWriter(bodyStream, Encoding.Unicode, leaveOpen: true);
        bodyWriter.Write((byte)0x01); // SQL_DFLT

        // The negotiated version: the SQL Server ODBC driver of Windows, which speaks TDS 7.1, rejects a server that
        // answers with another version ("SQL Server version 6.5 and all previous versions are no longer supported").
        WriteUInt32BigEndian(bodyWriter, tdsVersion);

        // SQL Server follows the program name with two NUL characters (MS-TDS 4.4), which are dropped when they do not fit
        WriteBVarChar(bodyWriter, programName + "\0\0");

        // ProgVersion (MS-TDS 2.2.7.14): MajorVer, MinorVer, BuildNumHi, BuildNumLow
        bodyWriter.Write(checked((byte)serverVersion.Major));
        bodyWriter.Write(checked((byte)serverVersion.Minor));
        WriteUInt16BigEndian(bodyWriter, checked((ushort)Math.Max(serverVersion.Build, 0)));
        bodyWriter.Flush();

        WriteToken(writer, token: 0xAD, bodyStream);
    }

    /// <summary>
    /// Acknowledges JSONSUPPORT, the only feature of FEATUREEXT that the server answers. SqlClient rejects a version that
    /// is not between 1 and the one it asked for.
    /// </summary>
    private static void WriteFeatureExtAckToken(BinaryWriter writer, byte jsonSupportVersion)
    {
        writer.Write(FeatureExtAckToken);
        writer.Write(FeatureJsonSupport);
        writer.Write((uint)1); // FeatureAckDataLen
        writer.Write(jsonSupportVersion);
        writer.Write(FeatureTerminator);
    }

    private static void WriteEnvironmentChangeToken(BinaryWriter writer, byte environmentType, string newValue, string oldValue)
    {
        using var bodyStream = new MemoryStream();
        using var bodyWriter = new BinaryWriter(bodyStream, Encoding.Unicode, leaveOpen: true);
        bodyWriter.Write(environmentType);
        WriteBVarChar(bodyWriter, newValue);
        WriteBVarChar(bodyWriter, oldValue);
        bodyWriter.Flush();

        WriteToken(writer, token: 0xE3, bodyStream);
    }

    private static void WriteInfoToken(BinaryWriter writer, TdsClientProtocol protocol, string message)
    {
        using var bodyStream = new MemoryStream();
        using var bodyWriter = new BinaryWriter(bodyStream, Encoding.Unicode, leaveOpen: true);
        bodyWriter.Write((uint)0);
        bodyWriter.Write((byte)1);
        bodyWriter.Write((byte)10);
        WriteUsVarChar(bodyWriter, Truncate(message, MaxTokenMessageLength));
        WriteBVarChar(bodyWriter, "TdsServer");
        WriteBVarChar(bodyWriter, string.Empty);
        WriteLineNumber(bodyWriter, protocol, lineNumber: 1);
        bodyWriter.Flush();

        WriteToken(writer, token: 0xAB, bodyStream);
    }

    private static void WriteErrorToken(BinaryWriter writer, TdsClientProtocol protocol, uint number, byte state, byte @class, string message)
    {
        using var bodyStream = new MemoryStream();
        using var bodyWriter = new BinaryWriter(bodyStream, Encoding.Unicode, leaveOpen: true);
        bodyWriter.Write(number);
        bodyWriter.Write(state);
        bodyWriter.Write(@class);
        WriteUsVarChar(bodyWriter, Truncate(message, MaxTokenMessageLength));
        WriteBVarChar(bodyWriter, "TdsServer");
        WriteBVarChar(bodyWriter, string.Empty);
        WriteLineNumber(bodyWriter, protocol, lineNumber: 1);
        bodyWriter.Flush();

        WriteToken(writer, token: 0xAA, bodyStream);
    }

    private static void WriteDoneToken(BinaryWriter writer, TdsClientProtocol protocol, ushort status, ulong rowCount)
    {
        WriteDoneToken(writer, protocol, DoneToken, status, CurCmdNone, rowCount);
    }

    private static void WriteDoneToken(BinaryWriter writer, TdsClientProtocol protocol, byte token, ushort status, ushort currentCommand, ulong rowCount)
    {
        writer.Write(token);
        writer.Write(status);
        writer.Write(currentCommand);

        // DoneRowCount is a ULONGLONG since TDS 7.2, and a ULONG before
        if (protocol.IsTds72OrLater)
        {
            writer.Write(rowCount);
        }
        else
        {
            writer.Write((uint)Math.Min(rowCount, uint.MaxValue));
        }
    }

    /// <summary>Writes the LineNumber of ERROR and INFO: a LONG since TDS 7.2, and a USHORT before.</summary>
    private static void WriteLineNumber(BinaryWriter writer, TdsClientProtocol protocol, ushort lineNumber)
    {
        if (protocol.IsTds72OrLater)
        {
            writer.Write((uint)lineNumber);
        }
        else
        {
            writer.Write(lineNumber);
        }
    }

    /// <summary>Writes the UserType of a column or of a RETURNVALUE: 0, as a ULONG since TDS 7.2, and a USHORT before.</summary>
    private static void WriteUserType(BinaryWriter writer, TdsClientProtocol protocol)
    {
        if (protocol.IsTds72OrLater)
        {
            writer.Write((uint)0);
        }
        else
        {
            writer.Write((ushort)0);
        }
    }

    private static void WriteTypeInfo(BinaryWriter writer, TdsColumn column, ColumnEncoding encoding)
    {
        switch (encoding.LegacyType)
        {
            case LegacyType.NVarChar:
                writer.Write((byte)0xE7); // NVARCHAR
                writer.Write(encoding.DeclaredLength);
                writer.Write(DefaultCollation);
                return;
            case LegacyType.NText:
                writer.Write((byte)0x63); // NTEXT
                writer.Write(int.MaxValue - 1); // the maximum length of SQL Server, in bytes
                writer.Write(DefaultCollation);
                return;
            case LegacyType.Text:
                writer.Write((byte)0x23); // TEXT
                writer.Write(int.MaxValue);
                writer.Write(DefaultCollation);
                return;
            case LegacyType.Image:
                writer.Write((byte)0x22); // IMAGE
                writer.Write(int.MaxValue);
                return;
        }

        switch (column.ColumnType)
        {
            case TdsColumnType.TinyInt:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x26); // INTN
                    writer.Write((byte)1);
                }
                else
                {
                    writer.Write((byte)0x30); // TINYINT
                }
                break;
            case TdsColumnType.SmallInt:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x26); // INTN
                    writer.Write((byte)2);
                }
                else
                {
                    writer.Write((byte)0x34); // SMALLINT
                }
                break;
            case TdsColumnType.Int32:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x26); // INTN
                    writer.Write((byte)4);
                }
                else
                {
                    writer.Write((byte)0x38); // INT
                }
                break;
            case TdsColumnType.Int64:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x26); // INTN
                    writer.Write((byte)8);
                }
                else
                {
                    writer.Write((byte)0x7F); // BIGINT
                }
                break;
            case TdsColumnType.Boolean:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x68); // BITN
                    writer.Write((byte)1);
                }
                else
                {
                    writer.Write((byte)0x32); // BIT
                }
                break;
            case TdsColumnType.Real:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x6D); // FLTN
                    writer.Write((byte)4);
                }
                else
                {
                    writer.Write((byte)0x3B); // REAL
                }
                break;
            case TdsColumnType.Double:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x6D); // FLTN
                    writer.Write((byte)8);
                }
                else
                {
                    writer.Write((byte)0x3E); // FLOAT
                }
                break;
            case TdsColumnType.Decimal:
                writer.Write((byte)0x6A); // DECIMALN
                writer.Write(DecimalMaxLength);
                writer.Write(DecimalPrecision);
                writer.Write(encoding.Scale);
                break;
            case TdsColumnType.Money:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x6E); // MONEYN
                    writer.Write((byte)8);
                }
                else
                {
                    writer.Write((byte)0x3C); // MONEY
                }
                break;
            case TdsColumnType.SmallMoney:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x6E); // MONEYN
                    writer.Write((byte)4);
                }
                else
                {
                    writer.Write((byte)0x7A); // SMALLMONEY
                }
                break;
            case TdsColumnType.Guid:
                writer.Write((byte)0x24); // GUIDN
                writer.Write((byte)16);
                break;
            case TdsColumnType.Date:
                writer.Write((byte)0x28); // DATEN carries no scale
                break;
            case TdsColumnType.Time:
                writer.Write((byte)0x29); // TIMEN
                writer.Write(TemporalScale);
                break;
            case TdsColumnType.DateTime:
                if (column.IsNullable)
                {
                    writer.Write((byte)0x6F); // DATETIMN
                    writer.Write((byte)8);
                }
                else
                {
                    writer.Write((byte)0x3D); // DATETIME
                }
                break;
            case TdsColumnType.DateTime2:
                writer.Write((byte)0x2A); // DATETIME2N
                writer.Write(TemporalScale);
                break;
            case TdsColumnType.DateTimeOffset:
                writer.Write((byte)0x2B); // DATETIMEOFFSETN
                writer.Write(TemporalScale);
                break;
            case TdsColumnType.Xml:
                writer.Write((byte)0xF1); // XML
                writer.Write((byte)0); // no schema collection
                break;
            case TdsColumnType.Binary:
                writer.Write((byte)0xA5); // VARBINARY
                writer.Write(encoding.DeclaredLength);
                break;
            case TdsColumnType.Json when !encoding.IsJsonSentAsText:
                writer.Write((byte)0xF4); // JSON
                break;
            case TdsColumnType.Char:
                writer.Write((byte)0xAF); // BIGCHAR
                writer.Write(encoding.DeclaredLength);
                writer.Write(DefaultCollation);
                break;
            case TdsColumnType.VarChar:
                writer.Write((byte)0xA7); // BIGVARCHAR
                writer.Write(encoding.DeclaredLength);
                writer.Write(DefaultCollation);
                break;
            case TdsColumnType.NChar:
                writer.Write((byte)0xEF); // NCHAR
                writer.Write(encoding.DeclaredLength);
                writer.Write(DefaultCollation);
                break;
            default:
                writer.Write((byte)0xE7); // NVARCHAR
                writer.Write(encoding.DeclaredLength);
                writer.Write(DefaultCollation);
                break;
        }
    }

    private static void WriteColumnValue(BinaryWriter writer, TdsColumn column, ColumnEncoding encoding, int payloadSizePerPacket, object? value)
    {
        if (value is null)
        {
            WriteNullValue(writer, column, encoding);
            return;
        }

        switch (encoding.LegacyType)
        {
            case LegacyType.NVarChar:
                WriteVariableLength(writer, Encoding.Unicode.GetBytes(FormatLegacyTemporal(value, column.ColumnType)), column, encoding);
                return;
            case LegacyType.NText:
                WriteTextPointerValue(writer, Encoding.Unicode.GetBytes(ConvertToSqlText(value, column.ColumnType)));
                return;
            case LegacyType.Text:
                WriteTextPointerValue(writer, DefaultCollationEncoding.GetBytes(ConvertToSqlText(value, column.ColumnType)));
                return;
            case LegacyType.Image:
                WriteTextPointerValue(writer, value as byte[] ?? Encoding.UTF8.GetBytes(value.ToString() ?? string.Empty));
                return;
        }

        switch (column.ColumnType)
        {
            case TdsColumnType.TinyInt:
                if (column.IsNullable)
                {
                    writer.Write((byte)1);
                }

                writer.Write(Convert.ToByte(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case TdsColumnType.SmallInt:
                if (column.IsNullable)
                {
                    writer.Write((byte)2);
                }

                writer.Write(Convert.ToInt16(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case TdsColumnType.Int32:
                if (column.IsNullable)
                {
                    writer.Write((byte)4);
                }

                writer.Write(Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case TdsColumnType.Int64:
                if (column.IsNullable)
                {
                    writer.Write((byte)8);
                }

                writer.Write(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case TdsColumnType.Boolean:
                if (column.IsNullable)
                {
                    writer.Write((byte)1);
                }

                writer.Write(Convert.ToBoolean(value, System.Globalization.CultureInfo.InvariantCulture) ? (byte)1 : (byte)0);
                break;
            case TdsColumnType.Real:
                if (column.IsNullable)
                {
                    writer.Write((byte)4);
                }

                writer.Write(Convert.ToSingle(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case TdsColumnType.Double:
                if (column.IsNullable)
                {
                    writer.Write((byte)8);
                }

                writer.Write(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case TdsColumnType.Decimal:
                WriteDecimalValue(writer, Convert.ToDecimal(value, CultureInfo.InvariantCulture), encoding.Scale);
                break;
            case TdsColumnType.Money:
                if (column.IsNullable)
                {
                    writer.Write((byte)8);
                }

                var money = (long)(Convert.ToDecimal(value, CultureInfo.InvariantCulture) * 10000m);
                writer.Write((int)(money >> 32));
                writer.Write((uint)money);
                break;
            case TdsColumnType.SmallMoney:
                if (column.IsNullable)
                {
                    writer.Write((byte)4);
                }

                writer.Write((int)(Convert.ToDecimal(value, CultureInfo.InvariantCulture) * 10000m));
                break;
            case TdsColumnType.Guid:
                writer.Write((byte)16);
                Span<byte> guidBytes = stackalloc byte[16];
                ToGuid(value).TryWriteBytes(guidBytes);
                writer.Write(guidBytes);
                break;
            case TdsColumnType.Date:
                writer.Write((byte)3);
                WriteUInt24LittleEndian(writer, ToDateTime(value).Subtract(DateTime.MinValue).Days);
                break;
            case TdsColumnType.Time:
                writer.Write((byte)5);
                WriteScaledTime(writer, ToTimeSpan(value));
                break;
            case TdsColumnType.DateTime:
                if (column.IsNullable)
                {
                    writer.Write((byte)8);
                }

                WriteSqlDateTimeValue(writer, ToDateTime(value));
                break;
            case TdsColumnType.DateTime2:
                writer.Write((byte)8);
                WriteDateTime2Value(writer, ToDateTime(value));
                break;
            case TdsColumnType.DateTimeOffset:
                writer.Write((byte)10);
                var offsetValue = ToDateTimeOffset(value);
                WriteDateTime2Value(writer, offsetValue.UtcDateTime);
                writer.Write((short)offsetValue.Offset.TotalMinutes);
                break;
            case TdsColumnType.Xml:
                WritePartiallyLengthPrefixed(writer, Encoding.Unicode.GetBytes(value.ToString() ?? string.Empty), payloadSizePerPacket);
                break;
            case TdsColumnType.Binary:
                var bytes = value as byte[] ?? Encoding.UTF8.GetBytes(value.ToString() ?? string.Empty);
                if (encoding.UsePartialLength)
                {
                    WritePartiallyLengthPrefixed(writer, bytes, payloadSizePerPacket);
                }
                else
                {
                    WriteVariableLength(writer, bytes, column, encoding);
                }

                break;
            case TdsColumnType.Json:
                // The json type carries UTF-8, and nvarchar(max) UTF-16
                var json = ConvertToSqlText(value, column.ColumnType);
                WritePartiallyLengthPrefixed(writer, (encoding.IsJsonSentAsText ? Encoding.Unicode : Encoding.UTF8).GetBytes(json), payloadSizePerPacket);
                break;
            default:
                var text = ConvertToSqlText(value, column.ColumnType);
                var textEncoding = GetTextEncoding(column.ColumnType);
                var isFixedLength = column.ColumnType is TdsColumnType.Char or TdsColumnType.NChar;
                var maxByteCount = textEncoding.GetMaxByteCount(text.Length);
                var buffer = ArrayPool<byte>.Shared.Rent(isFixedLength ? Math.Max(maxByteCount, encoding.DeclaredLength) : maxByteCount);
                try
                {
                    var length = textEncoding.GetBytes(text, buffer);
                    if (isFixedLength && length < encoding.DeclaredLength)
                    {
                        PadWithSpacesInPlace(buffer.AsSpan(0, encoding.DeclaredLength), length, column.ColumnType);
                        length = encoding.DeclaredLength;
                    }

                    var payload = buffer.AsSpan(0, length);
                    if (encoding.UsePartialLength)
                    {
                        WritePartiallyLengthPrefixed(writer, payload, payloadSizePerPacket);
                    }
                    else
                    {
                        WriteVariableLength(writer, payload, column, encoding);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                break;
        }
    }

    /// <summary>
    /// Pads a char or nchar value with spaces to the length of the column, as SQL Server stores it. The first
    /// <paramref name="payloadLength"/> bytes of <paramref name="result"/> hold the value, and the length of
    /// <paramref name="result"/> is the length of the column.
    /// </summary>
    private static void PadWithSpacesInPlace(Span<byte> result, int payloadLength, TdsColumnType columnType)
    {
        var padding = result[payloadLength..];
        if (columnType is TdsColumnType.NChar)
        {
            // A UTF-16 space; the length of an nchar column is even. The high byte of each space is zero.
            padding.Clear();
            for (var i = 0; i + 1 < padding.Length; i += sizeof(char))
            {
                padding[i] = (byte)' ';
            }
        }
        else
        {
            padding.Fill((byte)' ');
        }
    }

    private static void WriteVariableLength(BinaryWriter writer, ReadOnlySpan<byte> payload, TdsColumn column, ColumnEncoding encoding)
    {
        if (payload.Length > encoding.DeclaredLength)
        {
            throw new InvalidOperationException($"A value of the column '{column.Name}' is longer than its maximum length ({column.MaxLength}).");
        }

        writer.Write((ushort)payload.Length);
        writer.Write(payload);
    }

    private static void WriteCollationEnvironmentChangeToken(BinaryWriter writer, ReadOnlySpan<byte> collation)
    {
        using var bodyStream = new MemoryStream();
        using var bodyWriter = new BinaryWriter(bodyStream, Encoding.Unicode, leaveOpen: true);
        bodyWriter.Write((byte)7);
        bodyWriter.Write((byte)collation.Length);
        bodyWriter.Write(collation);
        bodyWriter.Write((byte)0);
        bodyWriter.Flush();

        WriteToken(writer, token: 0xE3, bodyStream);
    }

    private static void WriteNullValue(BinaryWriter writer, TdsColumn column, ColumnEncoding encoding)
    {
        switch (encoding.LegacyType)
        {
            case LegacyType.NVarChar:
                writer.Write(column.IsNullable ? (ushort)0xFFFF : (ushort)0);
                return;
            case LegacyType.NText or LegacyType.Text or LegacyType.Image:
                writer.Write((byte)0); // no text pointer
                return;
        }

        if (encoding.UsePartialLength)
        {
            WritePartiallyLengthPrefixedNull(writer);
            return;
        }

        switch (column.ColumnType)
        {
            case TdsColumnType.TinyInt:
                writer.Write((byte)0);
                break;
            case TdsColumnType.SmallInt:
                if (column.IsNullable)
                {
                    writer.Write((byte)0);
                }
                else
                {
                    writer.Write((short)0);
                }
                break;
            case TdsColumnType.Int32:
                if (column.IsNullable)
                {
                    writer.Write((byte)0);
                }
                else
                {
                    writer.Write(0);
                }
                break;
            case TdsColumnType.Int64:
                if (column.IsNullable)
                {
                    writer.Write((byte)0);
                }
                else
                {
                    writer.Write(0L);
                }
                break;
            case TdsColumnType.Boolean:
                writer.Write((byte)0);
                break;
            case TdsColumnType.Real:
                if (column.IsNullable)
                {
                    writer.Write((byte)0);
                }
                else
                {
                    writer.Write(0f);
                }
                break;
            case TdsColumnType.Double:
                if (column.IsNullable)
                {
                    writer.Write((byte)0);
                }
                else
                {
                    writer.Write(0d);
                }
                break;
            case TdsColumnType.Json:
            case TdsColumnType.Xml:
                WritePartiallyLengthPrefixedNull(writer);
                break;
            case TdsColumnType.Money:
            case TdsColumnType.DateTime:
                if (column.IsNullable)
                {
                    writer.Write((byte)0);
                }
                else
                {
                    writer.Write(0L);
                }
                break;
            case TdsColumnType.SmallMoney:
                if (column.IsNullable)
                {
                    writer.Write((byte)0);
                }
                else
                {
                    writer.Write(0);
                }
                break;
            case TdsColumnType.Decimal:
            case TdsColumnType.Guid:
            case TdsColumnType.Date:
            case TdsColumnType.Time:
            case TdsColumnType.DateTime2:
            case TdsColumnType.DateTimeOffset:
                writer.Write((byte)0);
                break;
            default:
                if (column.IsNullable)
                {
                    writer.Write((ushort)0xFFFF);
                }
                else
                {
                    writer.Write((ushort)0);
                }
                break;
        }
    }

    private static string ConvertToSqlText(object value, TdsColumnType columnType)
    {
        return columnType switch
        {
            TdsColumnType.Date => value switch
            {
                DateOnly dateOnly => dateOnly.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                DateTime dateTime => dateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            },
            TdsColumnType.Time => value switch
            {
                TimeOnly timeOnly => timeOnly.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                TimeSpan timeSpan => timeSpan.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
                _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            },
            TdsColumnType.DateTime => value is DateTime dt ? dt.ToString("O", System.Globalization.CultureInfo.InvariantCulture) : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            TdsColumnType.DateTime2 => value is DateTime dt ? dt.ToString("O", System.Globalization.CultureInfo.InvariantCulture) : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            TdsColumnType.DateTimeOffset => value is DateTimeOffset dto ? dto.ToString("O", System.Globalization.CultureInfo.InvariantCulture) : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            TdsColumnType.Guid => value is Guid guid ? guid.ToString("D") : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            TdsColumnType.Xml => value.ToString() ?? string.Empty,
            // The JSON TDS payload is textual JSON encoded as UTF-8.
            TdsColumnType.Json => value switch
            {
                string text => text,
                JsonNode jsonNode => jsonNode.ToJsonString(),
                JsonElement jsonElement => jsonElement.GetRawText(),
                JsonDocument jsonDocument => jsonDocument.RootElement.GetRawText(),
                _ => SerializeJsonWithReflection(value),
            },
            TdsColumnType.Decimal => Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture),
            TdsColumnType.Money => Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture),
            TdsColumnType.SmallMoney => Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture),
            TdsColumnType.UserDefined => value.ToString() ?? string.Empty,
            TdsColumnType.Table => value.ToString() ?? string.Empty,
            TdsColumnType.Variant => value.ToString() ?? string.Empty,
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    // Trimmed and Native AOT applications disable reflection-based serialization by default
    // (JsonSerializerIsReflectionEnabledByDefault=false). The trimmer then removes the reflection call.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Guarded by JsonSerializer.IsReflectionEnabledByDefault, which is false in trimmed applications")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Guarded by JsonSerializer.IsReflectionEnabledByDefault, which is false in Native AOT applications")]
    private static string SerializeJsonWithReflection(object value)
    {
        if (!JsonSerializer.IsReflectionEnabledByDefault)
            throw new InvalidOperationException($"Cannot serialize a value of type '{value.GetType()}' to JSON because reflection-based serialization is disabled. Return a string, a JsonNode, a JsonElement or a JsonDocument instead.");

        return JsonSerializer.Serialize(value, value.GetType());
    }

    private static void WriteToken(BinaryWriter writer, byte token, MemoryStream bodyStream)
    {
        writer.Write(token);
        writer.Write(checked((ushort)bodyStream.Length));
        writer.Write(bodyStream.ToArray());
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        // Do not split a surrogate pair, which would leave an unpaired surrogate in the message.
        var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return value[..length];
    }

    private static void WriteUsVarChar(BinaryWriter writer, string value)
    {
        var length = Math.Min(value.Length, ushort.MaxValue);
        writer.Write((ushort)length);
        writer.Write(Encoding.Unicode.GetBytes(value[..length]));
    }

    private static void WriteBVarChar(BinaryWriter writer, string value)
    {
        var length = Math.Min(value.Length, byte.MaxValue);
        writer.Write((byte)length);
        writer.Write(Encoding.Unicode.GetBytes(value[..length]));
    }

    private static void WriteUInt32BigEndian(BinaryWriter writer, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        writer.Write(bytes);
    }

    private static void WriteUInt16BigEndian(BinaryWriter writer, ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        writer.Write(bytes);
    }

    private static void WriteDecimalValue(BinaryWriter writer, decimal value, byte scale)
    {
        var magnitude = GetWireMagnitude(value, scale);

        writer.Write(DecimalMaxLength);
        writer.Write(value < 0 ? (byte)0 : (byte)1);
        writer.Write((ulong)magnitude);
        writer.Write((ulong)(magnitude >> 64));
    }

    /// <summary>
    /// Lifts the mantissa of <paramref name="value"/> to <paramref name="scale"/> to get the unscaled integer the
    /// wire format carries. The mantissa fits in 96 bits, but the rescaled magnitude does not, so the scaling runs
    /// on the same 128 bits the wire uses.
    /// </summary>
    private static UInt128 GetWireMagnitude(decimal value, byte scale)
    {
        Span<int> valueBits = stackalloc int[4];
        decimal.GetBits(value, valueBits);
        var valueScale = (byte)((valueBits[3] >> 16) & 0xFF);

        var magnitude = new UInt128((uint)valueBits[2], ((ulong)(uint)valueBits[1] << 32) | (uint)valueBits[0]);

        // Values only have more decimals than the column when the scale of the column is set explicitly
        for (; valueScale > scale; valueScale--)
        {
            (magnitude, var lostDigit) = UInt128.DivRem(magnitude, 10);
            if (lostDigit != UInt128.Zero)
            {
                throw new OverflowException($"The value '{value.ToString(CultureInfo.InvariantCulture)}' has more decimals than decimal({DecimalPrecision}, {scale})");
            }
        }

        var factor = UInt128.One;
        for (var i = valueScale; i < scale; i++)
        {
            factor *= 10;
        }

        // The magnitude has to stay within the precision advertised in the column metadata.
        if (magnitude > MaxDecimalMagnitude / factor)
        {
            throw new OverflowException($"The value '{value.ToString(CultureInfo.InvariantCulture)}' does not fit in decimal({DecimalPrecision}, {scale})");
        }

        return magnitude * factor;
    }

    /// <summary>Gets the largest magnitude a <c>decimal(<see cref="DecimalPrecision" />, s)</c> column can carry.</summary>
    private static UInt128 ComputeMaxDecimalMagnitude()
    {
        var result = UInt128.One;
        for (var i = 0; i < DecimalPrecision; i++)
        {
            result *= 10;
        }

        return result - 1;
    }

    /// <summary>Writes a <c>datetime</c> value: the days since 1900-01-01, then the time of day in 1/300 seconds.</summary>
    /// <remarks>
    /// The time is rounded to the nearest 1/300 second, as SQL Server and <see cref="System.Data.SqlTypes.SqlDateTime"/>
    /// do: .123 is sent as 37/300 (.1233) and the client reads .123, where truncating would give 36/300 (.120). A time
    /// that rounds up to the end of the day, such as 23:59:59.999, is midnight of the next day. As SQL Server does (error
    /// 242), a value out of the range of <c>datetime</c> once rounded, before 1753-01-01 or after 9999-12-31 23:59:59.997,
    /// is rejected.
    /// </remarks>
    /// <exception cref="OverflowException">The value, once rounded, is before 1753-01-01 or after 9999-12-31 23:59:59.997.</exception>
    private static void WriteSqlDateTimeValue(BinaryWriter writer, DateTime value)
    {
        var days = (value.Date - SqlEpoch).Days;
        var units = ((value.TimeOfDay.Ticks * 300) + (TimeSpan.TicksPerSecond / 2)) / TimeSpan.TicksPerSecond;
        if (units == SqlDateTimeUnitsPerDay)
        {
            days++;
            units = 0;
        }

        if (days is < SqlDateTimeMinDays or > SqlDateTimeMaxDays)
        {
            throw new OverflowException($"The value '{value.ToString("O", CultureInfo.InvariantCulture)}' is out of the range of datetime, from 1753-01-01 00:00:00 to 9999-12-31 23:59:59.997");
        }

        writer.Write(days);
        writer.Write((uint)units);
    }

    private static void WriteDateTime2Value(BinaryWriter writer, DateTime value)
    {
        WriteScaledTime(writer, value.TimeOfDay);
        WriteUInt24LittleEndian(writer, value.Subtract(DateTime.MinValue).Days);
    }

    private static void WriteScaledTime(BinaryWriter writer, TimeSpan value)
    {
        // TemporalScale is 7, so one unit is one tick.
        var ticks = value.Ticks;
        writer.Write((byte)ticks);
        writer.Write((byte)(ticks >> 8));
        writer.Write((byte)(ticks >> 16));
        writer.Write((byte)(ticks >> 24));
        writer.Write((byte)(ticks >> 32));
    }

    private static void WriteUInt24LittleEndian(BinaryWriter writer, int value)
    {
        writer.Write((byte)value);
        writer.Write((byte)(value >> 8));
        writer.Write((byte)(value >> 16));
    }

    private static Guid ToGuid(object value)
    {
        return value as Guid? ?? Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
    }

    private static DateTime ToDateTime(object value)
    {
        return value switch
        {
            DateTime dateTime => dateTime,
            DateOnly dateOnly => dateOnly.ToDateTime(TimeOnly.MinValue),
            DateTimeOffset dateTimeOffset => dateTimeOffset.DateTime,
            _ => Convert.ToDateTime(value, CultureInfo.InvariantCulture),
        };
    }

    private static DateTimeOffset ToDateTimeOffset(object value)
    {
        return value switch
        {
            DateTimeOffset dateTimeOffset => dateTimeOffset,
            DateTime dateTime => new DateTimeOffset(dateTime, TimeSpan.Zero),
            _ => DateTimeOffset.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        };
    }

    private static TimeSpan ToTimeSpan(object value)
    {
        return value switch
        {
            TimeSpan timeSpan => timeSpan,
            TimeOnly timeOnly => timeOnly.ToTimeSpan(),
            DateTime dateTime => dateTime.TimeOfDay,
            _ => TimeSpan.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        };
    }

    private static void WritePartiallyLengthPrefixed(BinaryWriter writer, ReadOnlySpan<byte> payload, int payloadSizePerPacket)
    {
        writer.Write((ulong)payload.Length);

        var offset = 0;
        while (offset < payload.Length)
        {
            // End each chunk on a TDS packet boundary so no chunk is ever continued in the next packet. When the length
            // of the chunk is the end of a packet, the chunk is a single byte: SqlClient copies the characters of a
            // chunk without reading the packet header in front of them, but it does read the header for a single byte.
            var positionInPacket = (int)(writer.BaseStream.Position % payloadSizePerPacket);
            var remainingInPacket = payloadSizePerPacket - positionInPacket - sizeof(int);
            var count = remainingInPacket switch
            {
                > 0 => remainingInPacket,
                0 => 1,
                < 0 => remainingInPacket + payloadSizePerPacket,
            };
            count = Math.Min(count, payload.Length - offset);

            writer.Write(count);
            writer.Write(payload.Slice(offset, count));
            offset += count;
        }

        writer.Write(0);
    }

    private static void WritePartiallyLengthPrefixedNull(BinaryWriter writer)
    {
        writer.Write(ulong.MaxValue);
    }

    /// <summary>
    /// Writes a value of text, ntext or image: a text pointer (B_VARBYTE of 16 bytes), a timestamp (8 bytes), the length
    /// of the data (LONG) and the data. The value is not stored, so the pointer and the timestamp are zeros.
    /// </summary>
    private static void WriteTextPointerValue(BinaryWriter writer, byte[] payload)
    {
        writer.Write((byte)16);
        writer.Write(stackalloc byte[16 + 8]);
        writer.Write(payload.Length);
        writer.Write(payload);
    }

    /// <summary>A column, and how its values are sent.</summary>
    public readonly record struct EncodedColumn(TdsColumn Column, ColumnEncoding Encoding);

    /// <param name="IsJsonSentAsText">Whether a json column is sent as nvarchar(max), because the client cannot read the json type.</param>
    /// <param name="LegacyType">The type the column is sent as, because the TDS version of the client does not have its type, or because it is a text or ntext column.</param>
    public readonly record struct ColumnEncoding(bool UsePartialLength, byte Scale, ushort DeclaredLength, bool IsJsonSentAsText = false, LegacyType LegacyType = LegacyType.None);

    /// <summary>The type of an older TDS version a column is sent as, when the TDS version of the client does not have its type, or when the column has this type.</summary>
    public enum LegacyType
    {
        /// <summary>The column is sent as its own type.</summary>
        None,

        /// <summary>A date, time, datetime2 or datetimeoffset column, sent as nvarchar before TDS 7.3.</summary>
        NVarChar,

        /// <summary>An ntext column, or a max column, json or xml, sent as ntext before TDS 7.2.</summary>
        NText,

        /// <summary>A text column, or a varchar(max) column, sent as text before TDS 7.2.</summary>
        Text,

        /// <summary>A varbinary(max) column, sent as image before TDS 7.2.</summary>
        Image,
    }
}
