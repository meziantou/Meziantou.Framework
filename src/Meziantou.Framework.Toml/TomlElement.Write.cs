using System.Buffers;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

public readonly partial struct TomlElement
{
    /// <summary>
    /// Writes the element with a writer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A table that is not inline, written where the writer expects a key, is written as key/value pairs followed by its
    /// sub-tables, with headers relative to the table. Otherwise the element is written as a value: a table as an inline
    /// table, and an array of tables as an array of inline tables.
    /// </para>
    /// <para>
    /// The values are copied as written in the document, except the TOML 1.1 syntax, which is written as TOML 1.0: the keys
    /// of a table defined by dotted keys are written under a header, and strings with escape sequences are encoded again.
    /// </para>
    /// </remarks>
    /// <param name="writer">The writer.</param>
    public void WriteTo(Utf8TomlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var document = Document;
        ref var row = ref Row;
        if (row.Kind == TomlDocument.RowKind.Table && writer.IsAtTableBody)
        {
            var path = new List<(int Start, int Length)>();
            WriteTableBody(writer, document, _row, path);
            return;
        }

        WriteValue(writer, document, _row);
    }

    private static void WriteTableBody(Utf8TomlWriter writer, TomlDocument document, int table, List<(int Start, int Length)> path)
    {
        TomlDepthHelper.EnsureSufficientExecutionStack();
        var buffer = document.Buffer;
        ref var tableRow = ref document.GetRow(table);

        // 1) The key/value pairs, 2) the sub-tables, 3) the arrays of tables
        for (var child = tableRow.FirstChild; child >= 0; child = document.GetRow(child).NextSibling)
        {
            ref var childRow = ref document.GetRow(child);
            if (childRow.Kind is TomlDocument.RowKind.Value or TomlDocument.RowKind.Array or TomlDocument.RowKind.InlineTable)
            {
                writer.WritePropertyNameRaw(buffer.Slice(childRow.KeyTokenStart, childRow.KeyTokenLength));
                WriteValue(writer, document, child);
            }
        }

        for (var child = tableRow.FirstChild; child >= 0; child = document.GetRow(child).NextSibling)
        {
            ref var childRow = ref document.GetRow(child);
            if (childRow.Kind == TomlDocument.RowKind.Table)
            {
                path.Add((childRow.KeyTokenStart, childRow.KeyTokenLength));
                if (NeedsHeader(document, childRow))
                {
                    writer.WriteHeaderRaw(buffer, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(path), isArrayOfTables: false);
                }

                WriteTableBody(writer, document, child, path);
                path.RemoveAt(path.Count - 1);
            }
        }

        for (var child = tableRow.FirstChild; child >= 0; child = document.GetRow(child).NextSibling)
        {
            ref var childRow = ref document.GetRow(child);
            if (childRow.Kind == TomlDocument.RowKind.ArrayOfTables)
            {
                path.Add((childRow.KeyTokenStart, childRow.KeyTokenLength));
                for (var element = childRow.FirstChild; element >= 0; element = document.GetRow(element).NextSibling)
                {
                    writer.WriteHeaderRaw(buffer, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(path), isArrayOfTables: true);
                    WriteTableBody(writer, document, element, path);
                }

                path.RemoveAt(path.Count - 1);
            }
        }
    }

    // A table that only contains tables does not need a header: the headers of its sub-tables define it
    private static bool NeedsHeader(TomlDocument document, in TomlDocument.Row table)
    {
        if (table.FirstChild < 0)
        {
            return true;
        }

        for (var child = table.FirstChild; child >= 0; child = document.GetRow(child).NextSibling)
        {
            if (document.GetRow(child).Kind is TomlDocument.RowKind.Value or TomlDocument.RowKind.Array or TomlDocument.RowKind.InlineTable)
            {
                return true;
            }
        }

        return false;
    }

    // A loop rather than a recursion: a value can be nested as deep as MaxDepth allows
    private static void WriteValue(Utf8TomlWriter writer, TomlDocument document, int index)
    {
        if (!IsContainer(document.GetRow(index).Kind))
        {
            WriteScalar(writer, document, index);
            return;
        }

        var buffer = document.Buffer;
        var stack = new Stack<(int Row, int Child)>();
        WriteStart(writer, document, index);
        stack.Push((index, document.GetRow(index).FirstChild));
        while (stack.Count > 0)
        {
            var (container, child) = stack.Pop();
            ref var containerRow = ref document.GetRow(container);
            var isTable = containerRow.Kind is TomlDocument.RowKind.Table or TomlDocument.RowKind.InlineTable;
            if (child < 0)
            {
                if (isTable)
                {
                    writer.WriteEndInlineTable();
                }
                else
                {
                    writer.WriteEndArray();
                }

                continue;
            }

            ref var childRow = ref document.GetRow(child);
            stack.Push((container, childRow.NextSibling));
            if (isTable)
            {
                writer.WritePropertyNameRaw(buffer.Slice(childRow.KeyTokenStart, childRow.KeyTokenLength));
            }

            if (IsContainer(childRow.Kind))
            {
                WriteStart(writer, document, child);
                stack.Push((child, childRow.FirstChild));
            }
            else
            {
                WriteScalar(writer, document, child);
            }
        }

        static bool IsContainer(TomlDocument.RowKind kind) => kind != TomlDocument.RowKind.Value;

        static void WriteStart(Utf8TomlWriter writer, TomlDocument document, int index)
        {
            if (document.GetRow(index).Kind is TomlDocument.RowKind.Table or TomlDocument.RowKind.InlineTable)
            {
                writer.WriteStartInlineTable();
            }
            else
            {
                writer.WriteStartArray();
            }
        }
    }

    private static void WriteScalar(Utf8TomlWriter writer, TomlDocument document, int index)
    {
        var buffer = document.Buffer;
        ref var row = ref document.GetRow(index);
        var token = row.Token;
        var raw = buffer.Slice(token.Start, token.Length);
        switch (token.Type)
        {
            // The escape sequences of TOML 1.1 (\e and \xHH) are written again with the escapes of TOML 1.0
            case Utf8TomlTokenType.String when (token.Flags & Utf8TomlTokenFlags.RawValue) == Utf8TomlTokenFlags.None:
            {
                var value = buffer.Slice(token.ValueStart, token.ValueLength);
                var rented = ArrayPool<byte>.Shared.Rent(value.Length);
                try
                {
                    var length = Utf8TomlStringDecoder.Decode(value, rented);
                    var style = (token.Flags & Utf8TomlTokenFlags.Multiline) != Utf8TomlTokenFlags.None ? TomlStringStyle.MultilineBasic : TomlStringStyle.Basic;
                    writer.WriteStringValue(rented.AsSpan(0, length), style);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }

                return;
            }

            // TOML 1.1 allows a time without seconds
            case Utf8TomlTokenType.LocalTime when raw.Length < 8:
            case Utf8TomlTokenType.LocalDateTime or Utf8TomlTokenType.OffsetDateTime when raw.Length < 19 || raw[16] != ':':
                writer.WriteDateTimeValue(Utf8TomlReader.TryGetTomlDateTime(buffer, token, out var dateTime) ? dateTime : default);
                return;

            default:
                writer.WriteRawValueCore(raw);
                return;
        }
    }
}
