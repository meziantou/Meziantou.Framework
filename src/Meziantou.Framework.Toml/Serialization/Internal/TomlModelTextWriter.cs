using System.Globalization;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Serialization.Internal;

// Writes a table of the document model as UTF-8, with the options of the serializer and the formatting of its metadata
internal static class TomlModelTextWriter
{
    private const int MaxDirectWriteDepth = 1000;

    /// <summary>
    /// Gets a value indicating whether every value of the table is one the converters write unchanged, such as a string
    /// or an integer, rather than a value they convert, such as a <see cref="Guid"/>, an enum or an object.
    /// </summary>
    public static bool CanWriteDirectly(TomlTable root, TomlSerializerOptions options)
    {
        // A loop rather than a recursion, with one frame per level: a container and the index of its next value. A table deeper
        // than MaxDepth is written by the converters, which report the error.
        var maxDepth = Math.Min(TomlDepthHelper.GetEffectiveMaxDepth(options.MaxDepth), MaxDirectWriteDepth);
        if (maxDepth < 1)
        {
            return false;
        }

        var frames = new List<(TomlNode Container, int Index, int Depth)>(capacity: 16) { (root, 0, 1) };
        while (frames.Count > 0)
        {
            var last = frames.Count - 1;
            var (container, index, depth) = frames[last];
            if (index == GetChildCount(container))
            {
                frames.RemoveAt(last);
                continue;
            }

            frames[last] = (container, index + 1, depth);
            var child = GetChild(container, index);
            if (depth + 1 > maxDepth)
            {
                return false;
            }

            switch (child)
            {
                case TomlValue { IsTomlPrimitive: false }:
                    return false;
                case TomlTable or TomlArray or TomlTableArray:
                    frames.Add((child, 0, depth + 1));
                    break;
            }
        }

        return true;
    }

    private static int GetChildCount(TomlNode container) => container switch
    {
        TomlTable table => table.Count,
        TomlArray array => array.Count,
        _ => ((TomlTableArray)container).Count,
    };

    private static TomlNode GetChild(TomlNode container, int index) => container switch
    {
        TomlTable table => table.GetValueAt(index),
        TomlArray array => array[index],
        _ => ((TomlTableArray)container)[index],
    };

    public static void WriteDocument(TomlOutputBuffer output, TomlTable root, TomlSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(options);

        var state = new State(output, options);
        var path = new List<string>();
        state.WriteTableBody(root, path, headerKind: HeaderKind.None, depth: 1);
    }

    private enum HeaderKind
    {
        None = 0,
        Table = 1,
        TableArrayElement = 2,
    }

    private sealed class State
    {
        private readonly TomlOutputBuffer _output;
        private readonly TomlSerializerOptions _options;
        private readonly int _effectiveMaxDepth;
        private readonly byte[] _newLine;
        private readonly int _indentSize;
        private int _indent;

        public State(TomlOutputBuffer output, TomlSerializerOptions options)
        {
            _output = output;
            _options = options;
            _effectiveMaxDepth = TomlDepthHelper.GetEffectiveMaxDepth(options.MaxDepth);
            _newLine = options.NewLine == TomlNewLineKind.CrLf ? "\r\n"u8.ToArray() : "\n"u8.ToArray();
            _indentSize = options.WriteIndented ? options.IndentSize : 0;
        }

        // The comments of a header are in the metadata of the table that contains it, under the key of the header
        public void WriteTableBody(TomlTable table, List<string> path, HeaderKind headerKind, int depth, TomlPropertiesMetadata? headerMetadata = null)
        {
            ValidateDepth(depth);

            // The header of a table and its entries are indented once per table they are nested in, like [a], then [a.b]
            _indent = _indentSize == 0 || path.Count <= 1 ? 0 : _indentSize * (path.Count - 1);
            var hasKeyValues = true;
            if (headerKind != HeaderKind.None)
            {
                if (ShouldWriteHeader(table, path[^1], headerKind, depth, headerMetadata))
                {
                    WriteHeader(path, headerKind, headerMetadata);
                }
                else
                {
                    // The headers of the sub-tables define the table, like [a.b] defines a. The blank lines before its header are kept.
                    WriteNewLineTrivia(headerMetadata, path[^1]);
                    hasKeyValues = false;
                }
            }

            // 1) scalar/array/inline-table key-values. A table whose header is not written has none.
            if (hasKeyValues)
            {
                foreach (var pair in table)
                {
                    var propertyMetadata = GetPropertyMetadata(table.PropertiesMetadata, pair.Key);
                    if (pair.Value is TomlTableArray tableArray)
                    {
                        if (IsWrittenAsKeyValue(tableArray, propertyMetadata, depth + 1))
                        {
                            WriteTableArrayInline(pair.Key, tableArray, table.PropertiesMetadata, depth);
                        }

                        continue;
                    }

                    if (pair.Value is TomlTable subTable && !ShouldInlineTable(subTable, depth + 1, propertyMetadata))
                    {
                        continue;
                    }

                    WriteKeyValuePair(table, pair.Key, pair.Value, depth);
                }
            }

            // 2) named tables
            foreach (var pair in table)
            {
                var propertyMetadata = GetPropertyMetadata(table.PropertiesMetadata, pair.Key);
                if (pair.Value is TomlTable subTable && !ShouldInlineTable(subTable, depth + 1, propertyMetadata))
                {
                    path.Add(pair.Key);
                    WriteTableBody(subTable, path, HeaderKind.Table, depth + 1, table.PropertiesMetadata);
                    path.RemoveAt(path.Count - 1);
                }
            }

            // 3) table arrays
            foreach (var pair in table)
            {
                if (pair.Value is not TomlTableArray { Count: > 0 } tableArray)
                {
                    continue;
                }

                var propertyMetadata = GetPropertyMetadata(table.PropertiesMetadata, pair.Key);
                if (IsWrittenAsKeyValue(tableArray, propertyMetadata, depth + 1))
                {
                    continue;
                }

                path.Add(pair.Key);
                WriteTableArray(tableArray, path, depth + 1, table.PropertiesMetadata);
                path.RemoveAt(path.Count - 1);
            }
        }

        private void WriteTableArray(TomlTableArray tableArray, List<string> path, int depth, TomlPropertiesMetadata? headerMetadata)
        {
            ValidateDepth(depth);
            for (var index = 0; index < tableArray.Count; index++)
            {
                if (index > 0)
                {
                    WriteNewLine();
                }

                // The key holds the comments of the first header only
                WriteTableBody(tableArray[index], path, HeaderKind.TableArrayElement, depth + 1, index == 0 ? headerMetadata : null);
            }
        }

        // A [table] header is not written when the table has no key/value of its own and the header of a sub-table or of an
        // array of tables defines it, like [a.b] defines a. The header of an element of an array of tables, of an empty table,
        // and a header with comments are always written.
        private bool ShouldWriteHeader(TomlTable table, string key, HeaderKind headerKind, int depth, TomlPropertiesMetadata? headerMetadata)
        {
            if (headerKind != HeaderKind.Table || HasComment(headerMetadata, key))
            {
                return true;
            }

            var hasChildHeader = false;
            foreach (var pair in table)
            {
                var propertyMetadata = GetPropertyMetadata(table.PropertiesMetadata, pair.Key);
                switch (pair.Value)
                {
                    case TomlTableArray tableArray when IsWrittenAsKeyValue(tableArray, propertyMetadata, depth + 1):
                        return true;
                    case TomlTableArray:
                        hasChildHeader = true;
                        break;
                    case TomlTable subTable when !ShouldInlineTable(subTable, depth + 1, propertyMetadata):
                        hasChildHeader = true;
                        break;
                    default:
                        return true;
                }
            }

            return !hasChildHeader;
        }

        // TOML has no header for an empty array of tables, so it is written as an empty array, like an inline array of tables
        private bool IsWrittenAsKeyValue(TomlTableArray tableArray, TomlPropertyMetadata? propertyMetadata, int depth)
        {
            return tableArray.Count == 0 ||
                ((propertyMetadata?.TableArrayStyle ?? _options.TableArrayStyle) == TomlTableArrayStyle.InlineArrayOfTables && IsInlineableTableArray(tableArray, depth));
        }

        private static bool HasComment(TomlPropertiesMetadata? metadata, string key)
        {
            if (GetPropertyMetadata(metadata, key) is not { } propertyMetadata)
            {
                return false;
            }

            return ContainsComment(propertyMetadata.LeadingTrivia) || ContainsComment(propertyMetadata.TrailingTrivia) || ContainsComment(propertyMetadata.TrailingTriviaAfterEndOfLine);

            static bool ContainsComment(List<TomlTriviaMetadata>? trivia) => trivia is not null && trivia.Exists(static item => item.Kind == TomlTriviaKind.Comment);
        }

        // The line endings of the trivia of a header that is not written: it has no comments, so they are its blank lines
        private void WriteNewLineTrivia(TomlPropertiesMetadata? metadata, string key)
        {
            if (GetPropertyMetadata(metadata, key) is not { } propertyMetadata)
            {
                return;
            }

            WriteNewLines(propertyMetadata.LeadingTrivia);
            WriteNewLines(propertyMetadata.TrailingTriviaAfterEndOfLine);

            void WriteNewLines(List<TomlTriviaMetadata>? trivia)
            {
                if (trivia is null)
                {
                    return;
                }

                foreach (var item in trivia)
                {
                    if (item.Kind == TomlTriviaKind.NewLine && item.Text is not null)
                    {
                        WriteTrivia(item);
                    }
                }
            }
        }

        private void WriteKeyValuePair(TomlTable table, string key, TomlNode value, int depth)
        {
            // Without metadata, a key has no comments and no display kind
            if (table.PropertiesMetadata is null)
            {
                WriteIndent();
                WriteKey(key);
                _output.Write(" = "u8);
                WriteValue(value, TomlPropertyDisplayKind.Default, depth, propertyMetadata: null);
                WriteNewLine();
                return;
            }

            WriteLeadingTrivia(table.PropertiesMetadata, key);

            WriteIndent();
            WriteKey(key);
            _output.Write(" = "u8);

            var displayKind = TomlPropertyDisplayKind.Default;
            var propertyMetadata = GetPropertyMetadata(table.PropertiesMetadata, key);
            if (propertyMetadata is not null)
            {
                displayKind = propertyMetadata.DisplayKind;
            }

            WriteValue(value, displayKind, depth, propertyMetadata);
            WriteTrailingTrivia(table.PropertiesMetadata, key);
            WriteNewLine();
            WriteTrailingTriviaAfterEndOfLine(table.PropertiesMetadata, key);
        }

        private static TomlPropertyMetadata? GetPropertyMetadata(TomlPropertiesMetadata? metadata, string key)
        {
            if (metadata is not null && metadata.TryGetProperty(key, out var propertyMetadata))
            {
                return propertyMetadata;
            }

            return null;
        }

        private bool ShouldInlineTable(TomlTable table, int depth, TomlPropertyMetadata? propertyMetadata)
        {
            ValidateDepth(depth);

            // The display kind is what a metadata store captured from the document, or what the user set
            switch (propertyMetadata?.DisplayKind)
            {
                case TomlPropertyDisplayKind.NoInline:
                    return false;
                case TomlPropertyDisplayKind.InlineTable when IsInlineableTable(table, maxMemberCount: int.MaxValue, depth):
                    return true;
            }

            if (table.IsInline)
            {
                return true;
            }

            return (propertyMetadata?.InlineTablePolicy ?? _options.InlineTablePolicy) switch
            {
                TomlInlineTablePolicy.Always => IsInlineableTable(table, maxMemberCount: int.MaxValue, depth),
                TomlInlineTablePolicy.WhenSmall => IsInlineableTable(table, maxMemberCount: 4, depth),
                _ => false,
            };
        }

        private bool IsInlineableTable(TomlTable table, int maxMemberCount, int depth)
        {
            ValidateDepth(depth);
            if (table.Count > maxMemberCount)
            {
                return false;
            }

            foreach (var pair in table)
            {
                if (pair.Value is TomlTableArray)
                {
                    return false;
                }

                if (pair.Value is TomlTable child && !IsInlineableTable(child, maxMemberCount: int.MaxValue, depth + 1))
                {
                    return false;
                }
            }

            return true;
        }

        private bool IsInlineableTableArray(TomlTableArray tableArray, int depth)
        {
            ValidateDepth(depth);
            for (var i = 0; i < tableArray.Count; i++)
            {
                if (!IsInlineableTable(tableArray[i], maxMemberCount: int.MaxValue, depth + 1))
                {
                    return false;
                }
            }

            return true;
        }

        private void WriteTableArrayInline(string key, TomlTableArray tableArray, TomlPropertiesMetadata? metadata, int depth)
        {
            WriteLeadingTrivia(metadata, key);
            WriteIndent();
            WriteKey(key);
            _output.Write(" = "u8);

            _output.Write((byte)'[');
            for (var i = 0; i < tableArray.Count; i++)
            {
                if (i > 0)
                {
                    _output.Write(", "u8);
                }

                WriteInlineTable(tableArray[i], depth + 2);
            }

            _output.Write((byte)']');
            WriteTrailingTrivia(metadata, key);
            WriteNewLine();
            WriteTrailingTriviaAfterEndOfLine(metadata, key);
        }

        private void WriteHeader(List<string> path, HeaderKind kind, TomlPropertiesMetadata? metadata)
        {
            var name = path[^1];
            WriteLeadingTrivia(metadata, name);

            WriteIndent();
            _output.Write(kind == HeaderKind.TableArrayElement ? "[["u8 : "["u8);
            for (var i = 0; i < path.Count; i++)
            {
                if (i > 0)
                {
                    _output.Write((byte)'.');
                }

                WriteKey(path[i]);
            }

            _output.Write(kind == HeaderKind.TableArrayElement ? "]]"u8 : "]"u8);
            WriteTrailingTrivia(metadata, name);
            WriteNewLine();
            WriteTrailingTriviaAfterEndOfLine(metadata, name);
        }

        private void WriteInlineTable(TomlTable table, int depth)
        {
            ValidateDepth(depth);
            _output.Write((byte)'{');

            var first = true;
            foreach (var pair in table)
            {
                if (!first)
                {
                    _output.Write(", "u8);
                }

                first = false;
                WriteKey(pair.Key);
                _output.Write(" = "u8);

                // Inside an inline table, tables and arrays of tables can only be written inline
                if (pair.Value is TomlTable nestedTable)
                {
                    WriteInlineTable(nestedTable, depth + 1);
                    continue;
                }

                if (pair.Value is TomlTableArray nestedTableArray)
                {
                    WriteInlineTableArray(nestedTableArray, depth + 1);
                    continue;
                }

                var propertyMetadata = GetPropertyMetadata(table.PropertiesMetadata, pair.Key);
                WriteValue(pair.Value, propertyMetadata?.DisplayKind ?? TomlPropertyDisplayKind.Default, depth, propertyMetadata);
            }

            _output.Write((byte)'}');
        }

        // An array of tables written as an array of inline tables
        private void WriteInlineTableArray(TomlTableArray tableArray, int depth)
        {
            ValidateDepth(depth);
            _output.Write((byte)'[');
            for (var i = 0; i < tableArray.Count; i++)
            {
                if (i > 0)
                {
                    _output.Write(", "u8);
                }

                WriteInlineTable(tableArray[i], depth + 1);
            }

            _output.Write((byte)']');
        }

        private void WriteValue(TomlNode node, TomlPropertyDisplayKind displayKind, int depth, TomlPropertyMetadata? propertyMetadata = null)
        {
            switch (node)
            {
                case TomlArray array:
                    WriteArray(array, depth + 1);
                    return;
                case TomlTable inlineTable when ShouldInlineTable(inlineTable, depth + 1, propertyMetadata):
                    WriteInlineTable(inlineTable, depth + 1);
                    return;
                case TomlTable:
                    throw new TomlException("Non-inline tables must be emitted as table headers.");
                case TomlTableArray:
                    throw new TomlException("Table arrays must be emitted as table headers or inline array of tables.");
            }

            // The common values, without boxing them
            switch (node)
            {
                case TomlValue<string> stringValue:
                    WriteString(stringValue.TypedValue, displayKind, propertyMetadata);
                    return;
                case TomlValue<long> int64Value:
                    TomlTextFormatter.WriteInteger(_output, int64Value.TypedValue, GetIntegerFormat(displayKind));
                    return;
                case TomlValue<double> doubleValue:
                    TomlTextFormatter.WriteDouble(_output, doubleValue.TypedValue);
                    return;
                case TomlValue<bool> booleanValue:
                    TomlTextFormatter.WriteBoolean(_output, booleanValue.TypedValue);
                    return;
                case TomlValue<TomlDateTime> dateTimeValue when displayKind == TomlPropertyDisplayKind.Default:
                    TomlTextFormatter.WriteDateTime(_output, dateTimeValue.TypedValue);
                    return;
            }

            var value = ((TomlValue)node).Value;
            switch (value)
            {
                case string s:
                    WriteString(s, displayKind, propertyMetadata);
                    return;
                case bool b:
                    TomlTextFormatter.WriteBoolean(_output, b);
                    return;
                case sbyte or byte or short or ushort or int or uint or long:
                    TomlTextFormatter.WriteInteger(_output, Convert.ToInt64(value, CultureInfo.InvariantCulture), GetIntegerFormat(displayKind));
                    return;
                case ulong u64:
                    if (u64 > long.MaxValue)
                    {
                        throw new TomlException($"TOML integers are limited to signed 64-bit. Value {u64} cannot be written.");
                    }

                    TomlTextFormatter.WriteInteger(_output, (long)u64, GetIntegerFormat(displayKind));
                    return;
                case float f32:
                    TomlTextFormatter.WriteSingle(_output, f32);
                    return;
                case double f64:
                    TomlTextFormatter.WriteDouble(_output, f64);
                    return;
                case decimal dec:
                    TomlTextFormatter.WriteDecimal(_output, dec);
                    return;
                case TomlFloatLiteral literal:
                    TomlTextFormatter.WriteFloatWithDecimalPoint(_output, literal.Text);
                    return;
                case TomlDateTime dt:
                    TomlTextFormatter.WriteDateTime(_output, dt);
                    return;
                case DateTime dateTime:
                    TomlTextFormatter.WriteDateTime(_output, TomlFormatHelper.ToTomlDateTime(dateTime, displayKind));
                    return;
                case DateTimeOffset dateTimeOffset:
                    TomlTextFormatter.WriteDateTime(_output, TomlFormatHelper.ToTomlDateTime(dateTimeOffset, displayKind));
                    return;
                case DateOnly dateOnly:
                    TomlTextFormatter.WriteDateTime(_output, TomlFormatHelper.ToTomlDateTime(dateOnly, displayKind));
                    return;
                case TimeOnly timeOnly:
                    TomlTextFormatter.WriteDateTime(_output, TomlFormatHelper.ToTomlDateTime(timeOnly, displayKind));
                    return;
                default:
                    throw new TomlException($"Unsupported TOML value `{value.GetType().FullName}`.");
            }
        }

        private static TomlIntegerFormat GetIntegerFormat(TomlPropertyDisplayKind displayKind) => displayKind switch
        {
            TomlPropertyDisplayKind.IntegerHexadecimal => TomlIntegerFormat.Hexadecimal,
            TomlPropertyDisplayKind.IntegerOctal => TomlIntegerFormat.Octal,
            TomlPropertyDisplayKind.IntegerBinary => TomlIntegerFormat.Binary,
            _ => TomlIntegerFormat.Decimal,
        };

        private void WriteArray(TomlArray array, int depth)
        {
            ValidateDepth(depth);
            _output.Write((byte)'[');
            for (var i = 0; i < array.Count; i++)
            {
                if (i > 0)
                {
                    _output.Write(", "u8);
                }

                // Inside an array, tables and arrays of tables can only be written inline
                var value = array[i];
                if (value is TomlTable nestedTable)
                {
                    WriteInlineTable(nestedTable, depth + 1);
                    continue;
                }

                if (value is TomlTableArray nestedTableArray)
                {
                    WriteInlineTableArray(nestedTableArray, depth + 1);
                    continue;
                }

                WriteValue(value, TomlPropertyDisplayKind.Default, depth);
            }

            _output.Write((byte)']');
        }

        private void ValidateDepth(int depth)
        {
            if (depth > _effectiveMaxDepth)
            {
                TomlDepthHelper.ThrowDepthExceeded(_effectiveMaxDepth);
            }

            TomlDepthHelper.EnsureSufficientExecutionStack();
        }

        private void WriteIndent()
        {
            if (_indent > 0)
            {
                _output.Write((byte)' ', _indent);
            }
        }

        private void WriteKey(string name)
        {
            TomlTextFormatter.WriteKey(_output, name, _options.StringStylePreferences.AllowHexEscapes);
        }

        private void WriteString(string value, TomlPropertyDisplayKind displayKind, TomlPropertyMetadata? propertyMetadata)
        {
            var preferences = _options.StringStylePreferences;
            var allowHexEscapes = propertyMetadata?.AllowHexEscapes ?? preferences.AllowHexEscapes;
            TomlStringStyle style;
            if (displayKind == TomlPropertyDisplayKind.Default)
            {
                style = propertyMetadata?.StringStyle ?? preferences.DefaultStyle;
                var preferLiteralWhenNoEscapes = propertyMetadata?.PreferLiteralWhenNoEscapes ?? preferences.PreferLiteralWhenNoEscapes;
                if (preferLiteralWhenNoEscapes && style == TomlStringStyle.Basic && TomlTextFormatter.IsSafeLiteral(value))
                {
                    style = TomlStringStyle.Literal;
                }
            }
            else
            {
                style = displayKind switch
                {
                    TomlPropertyDisplayKind.StringMulti => TomlStringStyle.MultilineBasic,
                    TomlPropertyDisplayKind.StringLiteral => TomlStringStyle.Literal,
                    TomlPropertyDisplayKind.StringLiteralMulti => TomlStringStyle.MultilineLiteral,
                    _ => TomlStringStyle.Basic,
                };
            }

            TomlTextFormatter.WriteString(_output, value, style, _newLine, allowHexEscapes);
        }

        private void WriteNewLine()
        {
            _output.Write(_newLine);
        }

        private void WriteLeadingTrivia(TomlPropertiesMetadata? metadata, string key)
        {
            if (metadata is null || !metadata.TryGetProperty(key, out var propertyMetadata) || propertyMetadata?.LeadingTrivia is null)
            {
                return;
            }

            // With WriteIndented, the writer indents the key or the header itself: the spaces before it in the source are not written,
            // or each round trip would indent it again
            var leadingTrivia = propertyMetadata.LeadingTrivia;
            var count = leadingTrivia.Count;
            if (_indentSize > 0 && count > 0 && leadingTrivia[count - 1].Kind == TomlTriviaKind.Whitespaces)
            {
                count--;
            }

            var endsWithComment = false;
            for (var i = 0; i < count; i++)
            {
                var trivia = leadingTrivia[i];
                if (trivia.Text is not null)
                {
                    WriteTrivia(trivia);
                    endsWithComment = trivia.Kind == TomlTriviaKind.Comment || (endsWithComment && trivia.Kind == TomlTriviaKind.Whitespaces);
                }
            }

            // A comment runs to the end of its line, so what follows must start on a new line
            if (endsWithComment)
            {
                WriteNewLine();
            }
        }

        private void WriteTrailingTrivia(TomlPropertiesMetadata? metadata, string key)
        {
            if (metadata is null || !metadata.TryGetProperty(key, out var propertyMetadata) || propertyMetadata?.TrailingTrivia is null)
            {
                return;
            }

            foreach (var trivia in propertyMetadata.TrailingTrivia)
            {
                if (trivia.Text is not null)
                {
                    WriteTrivia(trivia);
                }
            }
        }

        private void WriteTrailingTriviaAfterEndOfLine(TomlPropertiesMetadata? metadata, string key)
        {
            if (metadata is null || !metadata.TryGetProperty(key, out var propertyMetadata) || propertyMetadata?.TrailingTriviaAfterEndOfLine is null)
            {
                return;
            }

            var endsWithComment = false;
            foreach (var trivia in propertyMetadata.TrailingTriviaAfterEndOfLine)
            {
                if (trivia.Text is not null)
                {
                    WriteTrivia(trivia);
                    endsWithComment = trivia.Kind == TomlTriviaKind.Comment || (endsWithComment && trivia.Kind == TomlTriviaKind.Whitespaces);
                }
            }

            // The next key or header starts on the line after the comment
            if (endsWithComment)
            {
                WriteNewLine();
            }
        }

        // The trivia comes from the metadata store, so it can be any text: a comment containing a newline would add keys
        private void WriteTrivia(TomlTriviaMetadata trivia)
        {
            var text = trivia.Text!;
            var isValid = trivia.Kind switch
            {
                TomlTriviaKind.Comment => text.Length > 0 && text[0] == '#' && TomlTextFormatter.IsValidCommentText(text.AsSpan(1)),
                TomlTriviaKind.Whitespaces => text.AsSpan().IndexOfAnyExcept(' ', '\t') < 0,
                TomlTriviaKind.NewLine => text is "\n" or "\r\n",
                _ => false,
            };

            if (!isValid)
            {
                throw new TomlException($"The {trivia.Kind} trivia `{text.ToPrintableString()}` of the metadata is not valid TOML.");
            }

            // A line ending of the source is written like the other lines, with TomlSerializerOptions.NewLine
            if (trivia.Kind == TomlTriviaKind.NewLine)
            {
                WriteNewLine();
                return;
            }

            TomlTextFormatter.WriteUtf8(_output, text, "comment");
        }
    }
}
