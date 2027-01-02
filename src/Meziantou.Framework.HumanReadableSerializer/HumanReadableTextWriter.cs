using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable;

/// <summary>Writes human-readable text output with support for indentation, arrays, and objects.</summary>
/// <remarks>The text is written to a pooled buffer. The code that creates a writer disposes it; a converter or a formatter must not dispose the writer it receives.</remarks>
public sealed class HumanReadableTextWriter : IDisposable
{
    private const string Indentation = "  ";
    private const char ZeroWidthJoiner = '\u200D';

    private readonly PooledStringBuilder _text;
    private readonly HumanReadableSerializerOptions _options;
    private readonly Stack<Scope> _scopes = new();

    private int _indentation;
    private int _depth;
    private int _valueDepth;
    private string? _pendingArrayItemSeparator;

    // Cycle detection: the objects and arrays being written, from the root to the current one.
    // A cycle is a value that is already on this path. A visited set would also reject an instance
    // shared by two branches of the graph, which is not a cycle.
    private PathFrame[] _path = [];
    private int _pathCount;

    // The value whose converter is running and has not started an object or an array yet. StartObject/StartArray
    // push it on the path, so the value is tracked only when it is written as an object or an array, not as a scalar.
    private object? _pendingValue;

    // The location of the next object or array in its parent, set by WritePropertyName and StartArrayItem.
    // Only references are stored, so the path text is built only when a cycle is found.
    private string? _pendingPropertyName;
    private string? _pendingItemLabel;
    private int _pendingItemIndex = -1;

    private WriterContext _context;

    /// <summary>Initializes a new instance of the <see cref="HumanReadableTextWriter"/> class.</summary>
    /// <param name="options">The serialization options.</param>
    public HumanReadableTextWriter(HumanReadableSerializerOptions options)
        : this(options, initialCapacity: 0)
    {
    }

    internal HumanReadableTextWriter(HumanReadableSerializerOptions options, int initialCapacity)
    {
        _options = options;
        _text = new PooledStringBuilder(initialCapacity);
    }

    internal int Length => _text.Length;

    internal ReadOnlySpan<char> WrittenText => _text.AsSpan();

    // The text is the key of a dictionary: the names are never quoted
    internal bool IsWritingKey { get; init; }

    // The text is written again with another writer, which replaces the invisible characters. Replacing them twice could break the emoji sequences.
    internal bool KeepInvisibleCharacters { get; init; }

    // Makes the writer as new, whatever a converter wrote, and keeps its buffer
    internal void Reset()
    {
        _text.Clear();
        _scopes.Clear();
        _indentation = 0;
        _depth = 0;
        _valueDepth = 0;
        _pendingArrayItemSeparator = null;
        Array.Clear(_path, 0, _pathCount);
        _pathCount = 0;
        _pendingValue = null;
        _pendingPropertyName = null;
        _pendingItemLabel = null;
        _pendingItemIndex = -1;
        _context = WriterContext.None;
    }

    // Saves the state of the writer, to remove what a converter wrote before it threw an exception
    internal Checkpoint CreateCheckpoint() => new()
    {
        TextLength = _text.Length,
        ScopeCount = _scopes.Count,
        Indentation = _indentation,
        Depth = _depth,
        ValueDepth = _valueDepth,
        PendingArrayItemSeparator = _pendingArrayItemSeparator,
        PathCount = _pathCount,
        NextItemIndex = _pathCount > 0 ? _path[_pathCount - 1].NextItemIndex : 0,
        PendingValue = _pendingValue,
        PendingPropertyName = _pendingPropertyName,
        PendingItemLabel = _pendingItemLabel,
        PendingItemIndex = _pendingItemIndex,
        Context = _context,
    };

    // The objects, arrays and items that were open when the checkpoint was created must still be open
    internal void RestoreCheckpoint(in Checkpoint checkpoint)
    {
        _text.Truncate(checkpoint.TextLength);
        while (_scopes.Count > checkpoint.ScopeCount)
        {
            _scopes.Pop();
        }

        _indentation = checkpoint.Indentation;
        _depth = checkpoint.Depth;
        _valueDepth = checkpoint.ValueDepth;
        _pendingArrayItemSeparator = checkpoint.PendingArrayItemSeparator;
        while (_pathCount > checkpoint.PathCount)
        {
            PopPath();
        }

        if (_pathCount > 0)
        {
            _path[_pathCount - 1].NextItemIndex = checkpoint.NextItemIndex;
        }

        _pendingValue = checkpoint.PendingValue;
        _pendingPropertyName = checkpoint.PendingPropertyName;
        _pendingItemLabel = checkpoint.PendingItemLabel;
        _pendingItemIndex = checkpoint.PendingItemIndex;
        _context = checkpoint.Context;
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

        showInvisibleCharacters &= _options.ShowInvisibleCharactersInValues && !KeepInvisibleCharacters;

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

    private static void ReplaceInvisibleCharacters(PooledStringBuilder sb, ReadOnlySpan<char> value)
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
                var asciiLength = value[i..end].IndexOfAnyExceptInRange(' ', '~');
                if (asciiLength < 0)
                {
                    asciiLength = end - i;
                }

                if (asciiLength > 0)
                {
                    sb.Append(value.Slice(i, asciiLength));
                    i += asciiLength;
                    if (i >= value.Length)
                        break;
                }
            }

            var c = value[i];
            if (char.IsSurrogate(c))
            {
                if (Rune.DecodeFromUtf16(value[i..], out var rune, out var charsConsumed) is not OperationStatus.Done)
                {
                    // An unpaired surrogate is displayed as a replacement character or as nothing, and is lost when the text is encoded
                    AppendCodePoint(sb, c);
                    continue;
                }

                var visibleLength = charsConsumed;
                if (InvisibleCharacters.IsInvisible(rune))
                {
                    visibleLength = InvisibleCharacters.GetSubdivisionFlagTagsLength(value[..i], value[i..]);
                    if (visibleLength is 0)
                    {
                        AppendCodePoint(sb, rune.Value);
                        i += charsConsumed - 1;
                        continue;
                    }
                }

                sb.Append(value.Slice(i, visibleLength));
                i += visibleLength - 1;
            }
            else if (c is ' ' && i >= start && i < end)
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
            else if ((c is ZeroWidthJoiner && IsInEmojiSequence(value, i, ref graphemeClusterEnd)) || InvisibleCharacters.IsEmojiVariationSelector(value, i))
            {
                sb.Append(c);
            }
            else if (InvisibleCharacters.IsInvisible(new Rune(c)))
            {
                // Other spaces look like a regular space or like nothing at all, and have no control picture.
                // Format characters (e.g. soft hyphen, bidirectional marks and overrides) and C1 control characters are invisible too,
                // and a bidirectional override would even reorder the rest of the line when displayed.
                AppendCodePoint(sb, c);
            }
            else
            {
                sb.Append(c);
            }
        }

        static void AppendCodePoint(PooledStringBuilder sb, int codePoint)
        {
            Span<char> buffer = stackalloc char[8];
            _ = codePoint.TryFormat(buffer, out var charsWritten, "X4", CultureInfo.InvariantCulture);
            sb.Append("<U+");
            sb.Append(buffer[..charsWritten]);
            sb.Append('>');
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

    // Writes a text that comes from the value (a string, a StringBuilder, ...), as opposed to the text that represents another value (a number, a date, ...)
    internal void WriteTextValue(ReadOnlySpan<char> value)
    {
        if (_options.QuoteAmbiguousStrings && !IsWritingKey && AmbiguousStrings.IsAmbiguous(value))
        {
            WriteValue(AmbiguousStrings.Quote(value));
        }
        else
        {
            WriteValue(value);
        }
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
        _pendingPropertyName = propertyName;
        _pendingItemLabel = null;
        _pendingItemIndex = -1;
    }

    internal void EnterValue()
    {
        // A value usually nests a few converter calls per object or array level, hence the margin over MaxDepth
        var maxValueDepth = (_options.MaxDepth * 4L) + 16;
        if (_valueDepth >= maxValueDepth || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new HumanReadableSerializerException($"Current value depth ({_valueDepth + 1}) is larger than the maximum allowed value depth of {maxValueDepth} (derived from MaxDepth {_options.MaxDepth}). The object graph may contain a cycle.");

        _valueDepth++;
    }

    internal void ExitValue(object? previousPendingValue)
    {
        _valueDepth--;
        _pendingValue = previousPendingValue;

        // The location applies to the value that was just written, not to a later object written without a property name or an item
        _pendingPropertyName = null;
        _pendingItemLabel = null;
        _pendingItemIndex = -1;
    }

    internal bool IsPendingValue(object? value) => _pendingValue == value;

    internal void RestorePendingValue(object? previousPendingValue) => _pendingValue = previousPendingValue;

    // For a converter that writes the value it is converting a second time, as another type (e.g. the parts of a multipart content)
    internal void SetPendingValue(object value) => _pendingValue = value;

    /// <summary>Checks that <paramref name="value"/> is not already being written by one of its parents, and makes it the pending value.</summary>
    /// <returns><see langword="true"/> when the converter must write the value; <see langword="false"/> when a cycle marker was written instead.</returns>
    internal bool TryBeginValue(object? value, out object? previousPendingValue)
    {
        previousPendingValue = _pendingValue;

        // Strings and boxed value types cannot be part of a cycle: a box is a new instance each time
        if (value is null or string || value.GetType().IsValueType)
        {
            _pendingValue = null;
            return true;
        }

        for (var i = _pathCount - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_path[i].Value, value))
            {
                ReportCycle(value, i);
                _pendingValue = null;
                return false;
            }
        }

        _pendingValue = value;
        return true;
    }

    private void ReportCycle(object value, int targetIndex)
    {
        var targetPath = GetPathText(targetIndex + 1, appendPending: false);
        if (_options.CycleHandling is HumanReadableCycleHandling.WriteMarker)
        {
            Write("<cycle: " + targetPath + ">");
            WriteNewLine();
            return;
        }

        var currentPath = GetPathText(_pathCount, appendPending: true);
        throw new HumanReadableSerializerException($"Cycle detected: {currentPath} refers to {targetPath} ({GetShortTypeName(value.GetType())}).");
    }

    // The full name of a type (namespace and declaring types) makes the message hard to read, and the path already locates the value
    private static string GetShortTypeName(Type type)
    {
        if (type.IsArray)
            return GetShortTypeName(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";

        if (type == typeof(object))
            return "object";

        if (type == typeof(string))
            return "string";

        if (!type.IsGenericType)
            return type.Name;

        var name = type.Name;
        var arityIndex = name.IndexOf('`', StringComparison.Ordinal);
        if (arityIndex >= 0)
        {
            name = name[..arityIndex];
        }

        return name + "<" + string.Join(", ", type.GenericTypeArguments.Select(GetShortTypeName)) + ">";
    }

    private string GetPathText(int frameCount, bool appendPending)
    {
        var sb = new StringBuilder("$");

        // The root frame has no location
        for (var i = 1; i < frameCount; i++)
        {
            ref readonly var frame = ref _path[i];
            AppendSegment(sb, _path[i - 1].Value, frame.PropertyName, frame.ItemLabel, frame.ItemIndex);
        }

        if (appendPending)
        {
            AppendSegment(sb, frameCount > 0 ? _path[frameCount - 1].Value : null, _pendingPropertyName, _pendingItemLabel, _pendingItemIndex);
        }

        return sb.ToString();

        static void AppendSegment(StringBuilder sb, object? parent, string? propertyName, string? itemLabel, int itemIndex)
        {
            if (propertyName is not null)
            {
                if (propertyName.Length > 0 && propertyName.AsSpan().IndexOfAnyExcept(PropertyNameCharacters) < 0)
                {
                    sb.Append('.').Append(propertyName);
                }
                else
                {
                    AppendQuotedSegment(sb, propertyName);
                }
            }
            else if (!string.IsNullOrEmpty(itemLabel))
            {
                if (itemLabel.AsSpan().ContainsAny(EscapedPathCharacters))
                {
                    AppendQuotedSegment(sb, itemLabel);
                }
                else
                {
                    sb.Append('[').Append(itemLabel).Append(']');
                }
            }
            else if (itemIndex >= 0)
            {
                // The indices of the items of a multi-dimensional array are not kept as text, which would allocate a string per item
                if (parent is Array array && !array.GetType().IsSZArray)
                {
                    sb.Append('[').AppendJoin(", ", GetArrayIndices(array, itemIndex)).Append(']');
                }
                else
                {
                    sb.Append(CultureInfo.InvariantCulture, $"[{itemIndex}]");
                }
            }
        }

        // The path is always on one line, and two different names never give the same text
        static void AppendQuotedSegment(StringBuilder sb, string name)
        {
            sb.Append("[\"");
            foreach (var c in name)
            {
                _ = c switch
                {
                    '"' => sb.Append("\\\""),
                    '\\' => sb.Append(@"\\"),
                    '\r' => sb.Append(@"\r"),
                    '\n' => sb.Append(@"\n"),
                    '\t' => sb.Append(@"\t"),
                    '\f' => sb.Append(@"\f"),
                    _ when EscapedPathCharacters.Contains(c) => sb.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}"),
                    _ => sb.Append(c),
                };
            }

            sb.Append("\"]");
        }
    }

    private static string[] GetArrayIndices(Array array, int itemIndex)
    {
        var result = new string[array.Rank];
        for (var dimension = array.Rank - 1; dimension >= 0; dimension--)
        {
            (itemIndex, var index) = Math.DivRem(itemIndex, array.GetLength(dimension));
            result[dimension] = (array.GetLowerBound(dimension) + index).ToString(CultureInfo.InvariantCulture);
        }

        return result;
    }

    private static readonly SearchValues<char> PropertyNameCharacters = SearchValues.Create("_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    // The double quote, the backslash, the control characters (U+0085 is one of them) and the other line breaks
    private static readonly SearchValues<char> EscapedPathCharacters = SearchValues.Create([.. Enumerable.Range(0, 0xA0).Select(c => (char)c).Where(char.IsControl), '"', '\\', '\u2028', '\u2029']);

    private void PushPath()
    {
        if (_pathCount == _path.Length)
        {
            Array.Resize(ref _path, Math.Max(8, _path.Length * 2));
        }

        _path[_pathCount++] = new PathFrame(_pendingValue, _pendingPropertyName, _pendingItemLabel, _pendingItemIndex);

        // The value and its location are consumed: an object nested directly in this one is not the same value
        _pendingValue = null;
        _pendingPropertyName = null;
        _pendingItemLabel = null;
        _pendingItemIndex = -1;
    }

    private void PopPath()
    {
        if (_pathCount > 0)
        {
            _path[--_pathCount] = default;
        }
    }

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
        PushPath();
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
        PopPath();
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
        PushPath();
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
        PopPath();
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
        SetPendingItem(index);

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

        StartArrayItemScope();
    }

    /// <summary>Starts writing the item of a multi-dimensional array, without allocating the text of its indices.</summary>
    internal void StartArrayItem(ReadOnlySpan<int> indices)
    {
        SetPendingItem(label: null);

        Write("- [");
        for (var i = 0; i < indices.Length; i++)
        {
            if (i > 0)
            {
                _text.Append(", ");
            }

            _text.Append(indices[i]);
        }

        _text.Append("]:");
        _pendingArrayItemSeparator = " ";
        StartArrayItemScope();
    }

    private void SetPendingItem(string? label)
    {
        _pendingPropertyName = null;
        _pendingItemLabel = label;
        _pendingItemIndex = _pathCount > 0 ? _path[_pathCount - 1].NextItemIndex++ : -1;
    }

    private void StartArrayItemScope()
    {
        Indent(); // "- " is the same length as one indentation
        _context = WriterContext.ArrayItemStart;
        _scopes.Push(new Scope(this, unindent: true));
    }

    /// <summary>Starts writing an item of a collection whose order has no meaning. The items are sorted once they are all written.</summary>
    /// <returns>The position of the item in the text, to give to <see cref="SortArrayItems"/>.</returns>
    internal int StartUnorderedArrayItem()
    {
        // Write the line break and the indentation first, as they separate the items and do not move with them
        WritePendingText(indent: true, hasContent: true);
        var position = _text.Length;
        StartArrayItem();

        // The index of the item changes from one process to the next, so it must not be in the path of a cycle
        _pendingItemLabel = "*";
        return position;
    }

    /// <summary>Sorts the items written since the first position by their text, using an ordinal comparison.</summary>
    /// <remarks>
    /// The items are sorted in the buffer instead of being written separately, so that the cycle detection and the depth limit apply to them,
    /// and nested collections are written only once.
    /// </remarks>
    internal void SortArrayItems(ReadOnlySpan<int> positions)
    {
        if (positions.Length < 2)
            return;

        // The line break and the indentation between two items
        var separatorLength = _options.NewLine.Length + (_indentation * Indentation.Length);
        var start = positions[0];
        var text = _text.AsSpan()[start..].ToString();
        var items = new ReadOnlyMemory<char>[positions.Length];
        for (var i = 0; i < items.Length; i++)
        {
            var itemEnd = i + 1 < positions.Length ? positions[i + 1] - separatorLength - start : text.Length;
            items[i] = text.AsMemory((positions[i] - start)..itemEnd);
        }

        Array.Sort(items, static (a, b) => a.Span.SequenceCompareTo(b.Span));

        _text.Truncate(start);
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0)
            {
                _text.Append(_options.NewLine);
                _text.Append(' ', _indentation * Indentation.Length);
            }

            _text.Append(items[i].Span);
        }
    }

    /// <summary>Ends writing an array item.</summary>
    public void EndArrayItem()
    {
        _scopes.Pop().Dispose();
    }

    private void Indent() => _indentation++;

    private void Unindent() => _indentation--;

    public override string ToString() => _text.ToString();

    /// <summary>Releases the buffer that contains the text.</summary>
    /// <remarks>The text is lost: call <see cref="ToString"/> before disposing the writer.</remarks>
    public void Dispose() => _text.Dispose();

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

    /// <summary>The state of a writer: every field that changes when something is written.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly struct Checkpoint
    {
        public required int TextLength { get; init; }
        public required int ScopeCount { get; init; }
        public required int Indentation { get; init; }
        public required int Depth { get; init; }
        public required int ValueDepth { get; init; }
        public required string? PendingArrayItemSeparator { get; init; }
        public required int PathCount { get; init; }
        public required int NextItemIndex { get; init; }
        public required object? PendingValue { get; init; }
        public required string? PendingPropertyName { get; init; }
        public required string? PendingItemLabel { get; init; }
        public required int PendingItemIndex { get; init; }
        public required WriterContext Context { get; init; }
    }

    private struct PathFrame
    {
        public PathFrame(object? value, string? propertyName, string? itemLabel, int itemIndex)
        {
            Value = value;
            PropertyName = propertyName;
            ItemLabel = itemLabel;
            ItemIndex = itemIndex;
        }

        // null when the object or array is not tracked (a value type, or a converter that did not go through the serializer)
        public object? Value { get; }
        public string? PropertyName { get; }
        public string? ItemLabel { get; }
        public int ItemIndex { get; }
        public int NextItemIndex { get; set; }
    }

    internal enum WriterContext
    {
        None,
        PropertyName,
        ArrayItemStart,
        ObjectStart,
        NewLine,
    }
}
