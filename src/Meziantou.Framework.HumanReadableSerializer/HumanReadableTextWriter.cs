using System.Buffers;
using System.Runtime.CompilerServices;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable;

/// <summary>Writes human-readable text output with support for indentation, arrays, and objects.</summary>
public sealed class HumanReadableTextWriter
{
    private const string Indentation = "  ";
    private const char ZeroWidthJoiner = '\u200D';

    private readonly StringBuilder _text = new();
    private readonly HumanReadableSerializerOptions _options;
    private readonly Stack<Scope> _scopes = new();

    private int _indentation;
    private int _depth;
    private int _valueDepth;
    private string? _pendingArrayItemSeparator;

    private WriterContext _context;

    /// <summary>Initializes a new instance of the <see cref="HumanReadableTextWriter"/> class.</summary>
    /// <param name="options">The serialization options.</param>
    public HumanReadableTextWriter(HumanReadableSerializerOptions options)
    {
        _options = options;
    }

    // The separator after a property name or an array item marker is only written when content follows on the same line,
    // so an empty value does not leave trailing whitespace
    private void WritePendingText(bool indent, bool hasContent)
    {
        if (_context is WriterContext.NewLine)
        {
            _text.Append(_options.NewLine);
        }
        else if (_context is WriterContext.PropertyName && hasContent)
        {
            _text.Append(' ');
        }
        else if (_context is WriterContext.ArrayItemStart && hasContent)
        {
            _text.Append(_pendingArrayItemSeparator);
        }

        if (indent && _context is WriterContext.NewLine && _indentation > 0)
        {
            _text.Append(' ', _indentation * Indentation.Length);
        }

        _pendingArrayItemSeparator = null;
        _context = WriterContext.None;
    }

    private void Write(string value, bool showInvisibleCharacters = false)
    {
        Write(value.AsSpan(), showInvisibleCharacters);
    }

    private void Write(ReadOnlySpan<char> value, bool showInvisibleCharacters = false)
    {
        Write(value, showInvisibleCharacters, StringUtils.IsMultiLines(value));
    }

    private void Write(ReadOnlySpan<char> value, bool showInvisibleCharacters, bool multipleLines)
    {
        if (value.IsEmpty)
            return;

        showInvisibleCharacters &= _options.ShowInvisibleCharactersInValues;

        // Most values fit on one line, so they do not need the line enumerator
        if (!multipleLines)
        {
            WritePendingText(indent: true, hasContent: true);
            if (showInvisibleCharacters)
            {
                ReplaceInvisibleCharacters(_text, value);
            }
            else
            {
                _text.Append(value);
            }

            return;
        }

        var first = true;
        foreach (var (line, eol) in StringUtils.EnumerateLines(value))
        {
            if (!first)
            {
                WriteNewLine();
            }

            if (showInvisibleCharacters)
            {
                // The control pictures record the original end of line, so the actual line break
                // is normalized and indented the same way as when the option is disabled.
                var hasContent = !line.IsEmpty || !eol.IsEmpty;
                WritePendingText(indent: hasContent, hasContent);
                ReplaceInvisibleCharacters(_text, line);
                ReplaceInvisibleCharacters(_text, eol);
            }
            else
            {
                WritePendingText(indent: !line.IsEmpty, hasContent: !line.IsEmpty);
                _text.Append(line);
            }

            first = false;
        }
    }

    private void WriteNewLine()
    {
        _context = WriterContext.NewLine;
    }

    private static void ReplaceInvisibleCharacters(StringBuilder sb, ReadOnlySpan<char> value)
    {
        // A space is only visible between other characters, so leading and trailing whitespace is always encoded
        var start = 0;
        while (start < value.Length && IsSpaceOrZeroWidth(value[start]))
        {
            start++;
        }

        var end = value.Length;
        while (end > start && IsSpaceOrZeroWidth(value[end - 1]))
        {
            end--;
        }

        var graphemeClusterEnd = 0;
        for (var i = 0; i < value.Length; i++)
        {
            // Printable ASCII characters between the leading and trailing whitespace are written as is, so copy them in bulk
            if (i >= start && i < end)
            {
                var visibleLength = value[i..end].IndexOfAnyExceptInRange(' ', '~');
                if (visibleLength < 0)
                {
                    visibleLength = end - i;
                }

                if (visibleLength > 0)
                {
                    sb.Append(value.Slice(i, visibleLength));
                    i += visibleLength;
                    if (i >= value.Length)
                        break;
                }
            }

            var c = value[i];
            if (c is ' ' && i >= start && i < end)
            {
                sb.Append(c);
            }
            else if (c is >= '\u0000' and <= '\u0020') // Control characters: https://www.compart.com/en/unicode/block/U+2400
            {
                sb.Append((char)((short)'\u2400' + (short)c));
            }
            else if (c is '\u007F')
            {
                sb.Append('\u2421');
            }
            else if (c is ZeroWidthJoiner && IsInEmojiSequence(value, i, ref graphemeClusterEnd))
            {
                sb.Append(c);
            }
            else if (IsSpaceOrZeroWidth(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                // Other spaces look like a regular space or like nothing at all, and have no control picture.
                // Format characters (e.g. soft hyphen, bidirectional marks and overrides) and C1 control characters are invisible too,
                // and a bidirectional override would even reorder the rest of the line when displayed.
                sb.Append(CultureInfo.InvariantCulture, $"<U+{(int)c:X4}>");
            }
            else
            {
                sb.Append(c);
            }
        }

        static bool IsSpaceOrZeroWidth(char c) => char.IsWhiteSpace(c) || c is '\u200B' or '\u200C' or ZeroWidthJoiner or '\u2060' or '\uFEFF';
    }

    // A zero-width joiner combines emoji into a single one (e.g. a family), so it must be kept there.
    // Grapheme cluster rule GB11 only continues a cluster after a joiner that sits between two pictographic characters;
    // everywhere else, the joiner is the last character of its cluster. Indic conjuncts can also continue the cluster
    // (rule GB9c), but with a letter, which is why the next character must also be a symbol.
    private static bool IsInEmojiSequence(ReadOnlySpan<char> value, int index, ref int graphemeClusterEnd)
    {
        while (graphemeClusterEnd <= index)
        {
            graphemeClusterEnd += StringInfo.GetNextTextElementLength(value[graphemeClusterEnd..]);
        }

        if (index + 1 >= graphemeClusterEnd)
            return false;

        return Rune.DecodeFromUtf16(value[(index + 1)..], out var next, out _) is OperationStatus.Done
            && Rune.GetUnicodeCategory(next) is UnicodeCategory.OtherSymbol;
    }

    /// <summary>Writes a value to the output.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteValue(ReadOnlySpan<char> value)
    {
        var multipleLines = StringUtils.IsMultiLines(value);
        if (multipleLines)
        {
            var indent = _text.Length > 0 && _context is not WriterContext.ArrayItemStart;
            if (indent)
            {
                Indent();
                WriteNewLine();
            }

            Write(value, showInvisibleCharacters: true, multipleLines: true);

            if (indent)
            {
                Unindent();
            }

            WriteNewLine();
        }
        else
        {
            Write(value, showInvisibleCharacters: true, multipleLines: false);
            WriteNewLine();
        }
    }

    /// <summary>Writes a value to the output.</summary>
    /// <param name="value">The value to write.</param>
    public void WriteValue(string value)
    {
        WriteValue(value.AsSpan());
    }

    // Formats into a stack buffer, so writing a number or a date does not allocate a string
    internal void WriteFormattableValue<T>(T value, string? format = null)
        where T : ISpanFormattable
    {
        Span<char> buffer = stackalloc char[128];
        if (value.TryFormat(buffer, out var charsWritten, format, CultureInfo.InvariantCulture))
        {
            WriteValue(buffer[..charsWritten]);
        }
        else
        {
            WriteValue(value.ToString(format, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Writes a formatted value to the output using the formatter for the specified media type.</summary>
    /// <param name="mediaTypeName">The media type name (e.g., "application/json").</param>
    /// <param name="value">The value to write.</param>
    public void WriteFormattedValue(string mediaTypeName, string value)
    {
        var formatter = _options.GetFormatter(mediaTypeName);
        if (formatter is null)
        {
            WriteValue(value);
            return;
        }

        formatter.Format(this, value, _options);
    }

    /// <summary>Writes a null value to the output.</summary>
    public void WriteNullValue()
    {
        Write("<null>");
        WriteNewLine();
    }

    /// <summary>Writes a property name to the output.</summary>
    /// <param name="propertyName">The name of the property.</param>
    public void WritePropertyName(string propertyName)
    {
        // Property names go through the same replacement as values: a name containing a newline
        // would otherwise be indistinguishable from several properties.
        Write(propertyName, showInvisibleCharacters: true);
        Write(":");
        _context = WriterContext.PropertyName;
    }

    internal void EnterValue()
    {
        // A value usually nests a few converter calls per object or array level, hence the margin over MaxDepth
        var maxValueDepth = (_options.MaxDepth * 4L) + 16;
        if (_valueDepth >= maxValueDepth || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new HumanReadableSerializerException($"Current value depth ({_valueDepth + 1}) is larger than the maximum allowed value depth of {maxValueDepth} (derived from MaxDepth {_options.MaxDepth}). The object graph may contain a cycle.");

        _valueDepth++;
    }

    internal void ExitValue() => _valueDepth--;

    private void IncrementDepth()
    {
        // Only increment once the limit is known to be respected. Incrementing first would leave
        // the depth permanently inflated when a caller catches the exception and keeps writing.
        if (_depth >= _options.MaxDepth)
            throw new HumanReadableSerializerException($"Current depth ({_depth + 1}) is equal to or larger than the maximum allowed depth of {_options.MaxDepth}. Cannot write the next object or array");

        _depth++;
    }

    /// <summary>Starts writing an object.</summary>
    public void StartObject()
    {
        IncrementDepth();
        if (_text.Length > 0 && _context != WriterContext.ArrayItemStart)
        {
            WriteNewLine();
            Indent();
            _scopes.Push(new Scope(this, unindent: true));
        }
        else
        {
            _scopes.Push(new Scope(this, unindent: false));
        }
    }

    /// <summary>Ends writing an object.</summary>
    public void EndObject()
    {
        _depth--;
        _scopes.Pop().Dispose();
    }

    /// <summary>Writes an empty object to the output.</summary>
    public void WriteEmptyObject()
    {
        WriteValue("{}");
    }

    /// <summary>Starts writing an array.</summary>
    public void StartArray()
    {
        IncrementDepth();
        if (_text.Length > 0 && _context != WriterContext.ArrayItemStart)
        {
            WriteNewLine();
            Indent();
            _scopes.Push(new Scope(this, unindent: true));
        }
        else
        {
            _scopes.Push(new Scope(this, unindent: false));
        }
    }

    /// <summary>Ends writing an array.</summary>
    public void EndArray()
    {
        _depth--;
        _scopes.Pop().Dispose();
    }

    /// <summary>Writes an empty array to the output.</summary>
    public void WriteEmptyArray()
    {
        WriteValue("[]");
    }

    /// <summary>Starts writing an array item.</summary>
    /// <param name="index">An optional index or label for the array item.</param>
    public void StartArrayItem(string? index = null)
    {
        if (string.IsNullOrEmpty(index))
        {
            // Same output as the general case below, without allocating the marker strings
            Write("-");
            _pendingArrayItemSeparator = " ";
        }
        else
        {
            var marker = "- " + index;
            var trimmedMarker = marker.TrimEnd(' ');
            Write(trimmedMarker);
            _pendingArrayItemSeparator = marker[trimmedMarker.Length..];
        }

        Indent(); // "- " is the same length as one indentation
        _context = WriterContext.ArrayItemStart;
        _scopes.Push(new Scope(this, unindent: true));
    }

    /// <summary>Ends writing an array item.</summary>
    public void EndArrayItem()
    {
        _scopes.Pop().Dispose();
    }

    private void Indent() => _indentation++;

    private void Unindent() => _indentation--;

    public override string ToString() => _text.ToString();

    private readonly struct Scope
    {
        private readonly HumanReadableTextWriter _writer;
        private readonly bool _unindent;

        internal Scope(HumanReadableTextWriter writer, bool unindent)
        {
            _writer = writer;
            _unindent = unindent;
        }

        public void Dispose()
        {
            if (_unindent)
            {
                _writer.Unindent();
            }

            _writer._context = WriterContext.NewLine;
        }
    }

    private enum WriterContext
    {
        None,
        PropertyName,
        ArrayItemStart,
        ObjectStart,
        NewLine,
    }
}
