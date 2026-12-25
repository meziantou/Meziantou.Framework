using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A JSON Parse Record (https://tc39.es/proposal-json-parse-with-source/): the value of a JSON value, its source text
/// (primitive values) and the records of its elements or entries.
/// </summary>
internal sealed class JsonParseRecord(JsValue value, int sourceStart, int sourceLength)
{
    public JsValue Value { get; } = value;

    public int SourceStart { get; } = sourceStart;

    public int SourceLength { get; } = sourceLength;

    public List<JsonParseRecord>? Elements { get; set; }

    public Dictionary<PropertyKey, JsonParseRecord>? Entries { get; set; }
}

/// <summary>
/// Parses a JSON text (https://tc39.es/ecma262/#sec-json.parse, ECMA-404) into JavaScript values. The containers are
/// kept in an explicit stack, so the nesting depth is limited by the memory only.
/// </summary>
internal sealed class JsonParser
{
    private const int MaxCachedKeyLength = 32;
    private const int MaxCachedKeys = 4096;

    // The limits of the engine are checked each time this many characters are read
    private const int WorkCheckInterval = 4096;

    // The characters that end the fast scan of a string: the quote, the backslash and the control characters
    private static readonly SearchValues<char> StringSpecialCharacters = SearchValues.Create("\"\\\u0000\u0001\u0002\u0003\u0004\u0005\u0006\u0007\u0008\u0009\u000A\u000B\u000C\u000D\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F");

    private readonly string _text;
    private readonly JsObject _objectPrototype;
    private readonly JsRealm _realm;
    private readonly bool _trackSource;
    // The pending elements of the arrays being parsed, reused by the next parse of the thread: a large array would otherwise
    // grow a new list in the large object heap at each parse. A nested parse (none runs user code today) gets a new one.
    [ThreadStatic]
    private static List<JsValue>? s_cachedElements;

    private const int MaxCachedElementsCapacity = 1024 * 1024;

    private readonly List<JsValue> _elements = Interlocked.Exchange(ref s_cachedElements, null) ?? [];
    private readonly List<JsonParseRecord> _elementRecords = [];
    private readonly List<Frame> _stack = [];
    private Dictionary<string, CachedKey>? _keyCache;
    private StringBuilder? _builder;
    private int _position;
    private int _lastWorkCheck;

    // The ThrowCompletion of the SyntaxError of the text, once a method has failed
    private JsValue _error;

    private JsonParser(JsRealm realm, string text, bool trackSource)
    {
        _realm = realm;
        _text = text;
        _objectPrototype = realm.Intrinsics.ObjectPrototype;
        _trackSource = trackSource;
    }

    /// <summary>
    /// ParseJSON(text): the value, and its parse record when <paramref name="record"/> is requested (a reviver is used), or the
    /// <see cref="ThrowCompletion"/> of the SyntaxError.
    /// </summary>
    public static JsValue Parse(JsRealm realm, string text, bool trackSource, out JsonParseRecord? record)
    {
        var parser = new JsonParser(realm, text, trackSource);
        try
        {
            return parser.ParseText(out record);
        }
        finally
        {
            parser.ReleaseElements();
        }
    }

    /// <summary>
    /// Checks that the text is a JSON text whose value is not an object nor an array (JSON.rawJSON): the result is the <see
    /// cref="ThrowCompletion"/> of the SyntaxError otherwise.
    /// </summary>
    public static JsValue ValidatePrimitive(JsRealm realm, string text)
    {
        var parser = new JsonParser(realm, text, trackSource: false);
        try
        {
            parser.SkipWhiteSpace();
            if (parser._position < text.Length && text[parser._position] is '{' or '[')
                return parser.FailUnexpectedToken();

            return parser.ParseText(out _);
        }
        finally
        {
            parser.ReleaseElements();
        }
    }

    private void ReleaseElements()
    {
        if (_elements.Capacity <= MaxCachedElementsCapacity)
        {
            // An error leaves the elements of the unclosed arrays
            _elements.Clear();
            s_cachedElements = _elements;
        }
    }

    /// <summary>Counts the characters read since the last call as work of the engine, which checks its limits.</summary>
    private void CountWork(int position)
    {
        var length = position - _lastWorkCheck;
        _lastWorkCheck = position;
        JsEngine.CountCurrentWork(length);
    }

    /// <summary>Adds an item to a list, and checks the memory limit before the list allocates a large array.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Add<T>(List<T> list, T item)
    {
        if (list.Count == list.Capacity)
        {
            JsEngine.EnsureCurrentCanAllocate(list.Capacity * 2L * Unsafe.SizeOf<T>());
        }

        list.Add(item);
    }

    private JsValue ParseText(out JsonParseRecord? record)
    {
        var value = ParseValue(out record);
        if (value.Cell is ThrowCompletion)
            return value;

        SkipWhiteSpace();
        if (_position < _text.Length)
            return Fail("Unexpected non-whitespace character after JSON", inJson: false);

        return value;
    }

    private JsValue ParseValue(out JsonParseRecord? rootRecord)
    {
        rootRecord = null;
        var text = _text;
        while (true)
        {
            // Read a value: a primitive value, or the start of a container
            SkipWhiteSpace();
            if (_position - _lastWorkCheck >= WorkCheckInterval)
            {
                CountWork(_position);
            }

            if (_position >= text.Length)
                return FailUnexpectedEnd();

            JsValue value;
            JsonParseRecord? record = null;
            var start = _position;
            var c = text[_position];
            switch (c)
            {
                case '{':
                    _position++;
                    SkipWhiteSpace();
                    if (_position < text.Length && text[_position] == '}')
                    {
                        _position++;
                        value = new JsObject(_objectPrototype);
                        if (_trackSource)
                        {
                            record = new JsonParseRecord(value, start, _position - start) { Entries = [] };
                        }

                        break;
                    }

                    var obj = new JsObject(_objectPrototype);
                    if (!TryParsePropertyName(out var firstKey, out var firstCachedKey))
                        return _error;

                    Add(_stack, new Frame(obj, firstKey, firstCachedKey, _trackSource ? [] : null));
                    continue;

                case '[':
                    _position++;
                    SkipWhiteSpace();
                    if (_position < text.Length && text[_position] == ']')
                    {
                        _position++;
                        value = new JsArray(_realm.Intrinsics.ArrayPrototype);
                        if (_trackSource)
                        {
                            record = new JsonParseRecord(value, start, _position - start) { Elements = [] };
                        }

                        break;
                    }

                    Add(_stack, new Frame(_elements.Count, _elementRecords.Count));
                    continue;

                case '"':
                    if (ParseString() is not { } str)
                        return _error;

                    value = JsValue.FromJsString(JsString.Create(str));
                    break;

                case 't':
                    if (!TryReadLiteral("true"))
                        return _error;

                    value = JsValue.True;
                    break;

                case 'f':
                    if (!TryReadLiteral("false"))
                        return _error;

                    value = JsValue.False;
                    break;

                case 'n':
                    if (!TryReadLiteral("null"))
                        return _error;

                    value = JsValue.Null;
                    break;

                default:
                    if (c == '-' || char.IsAsciiDigit(c))
                    {
                        value = ParseNumber();
                        if (value.Cell is ThrowCompletion)
                            return value;

                        break;
                    }

                    return FailUnexpectedToken();
            }

            if (_trackSource && record is null)
            {
                record = new JsonParseRecord(value, start, _position - start);
            }

            // Add the value to the enclosing containers, closing the containers that end after it
            while (true)
            {
                if (_stack.Count == 0)
                {
                    rootRecord = record;
                    return value;
                }

                var frameIndex = _stack.Count - 1;
                var frame = _stack[frameIndex];
                SkipWhiteSpace();
                if (frame.Object is { } container)
                {
                    AddProperty(container, frame.Key, frame.CachedKey, value);
                    if (frame.Entries is { } entries)
                    {
                        entries[frame.Key] = record!;
                    }

                    if (_position < text.Length && text[_position] == ',')
                    {
                        _position++;
                        SkipWhiteSpace();
                        if (!TryParsePropertyName(out frame.Key, out frame.CachedKey))
                            return _error;

                        _stack[frameIndex] = frame;
                        break;
                    }

                    if (_position < text.Length && text[_position] == '}')
                    {
                        _position++;
                        _stack.RemoveAt(frameIndex);
                        value = container;
                        if (_trackSource)
                        {
                            record = new JsonParseRecord(value, 0, 0) { Entries = frame.Entries };
                        }

                        continue;
                    }

                    return FailExpected("',' or '}' after property value");
                }
                else
                {
                    Add(_elements, value);
                    if (_trackSource)
                    {
                        Add(_elementRecords, record!);
                    }

                    if (_position < text.Length && text[_position] == ',')
                    {
                        _position++;
                        break;
                    }

                    if (_position < text.Length && text[_position] == ']')
                    {
                        _position++;
                        _stack.RemoveAt(frameIndex);
                        var count = _elements.Count - frame.ElementsStart;
                        JsEngine.EnsureCurrentCanAllocate((long)count * Unsafe.SizeOf<JsValue>());
                        var array = JsArray.Create(_realm, CollectionsMarshal.AsSpan(_elements).Slice(frame.ElementsStart, count));
                        _elements.RemoveRange(frame.ElementsStart, count);
                        value = array;
                        if (_trackSource)
                        {
                            var elementRecords = _elementRecords.GetRange(frame.RecordsStart, count);
                            _elementRecords.RemoveRange(frame.RecordsStart, count);
                            record = new JsonParseRecord(value, 0, 0) { Elements = elementRecords };
                        }

                        continue;
                    }

                    return FailExpected("',' or ']' after array element");
                }
            }
        }
    }

    /// <summary>Adds a property to an object being parsed (CreateDataProperty).</summary>
    private static void AddProperty(JsObject obj, in PropertyKey key, CachedKey? cachedKey, JsValue value)
    {
        // The objects of an array often have the same keys in the same order: the shapes they go through are the same
        var map = obj.Map;
        if (cachedKey is not null && cachedKey.TransitionFrom is { } from && ReferenceEquals(map, from))
        {
            // The key is not in the shape (its child by the key has one more property): not a duplicate key
            obj.AddPropertyForCache(cachedKey.TransitionTo!, value);
            return;
        }

        // Duplicate keys: the last value wins, at the position of the first one
        obj.SetOwnSlot(key, value, PropertyFlags.Default);
        if (cachedKey is not null && map is Shape shape && obj.Map is Shape next && ReferenceEquals(next.Parent, shape) && next.Count == shape.Count + 1)
        {
            cachedKey.TransitionFrom = shape;
            cachedKey.TransitionTo = next;
        }
    }

    /// <summary>Parses a property name and the colon that follows it.</summary>
    private bool TryParsePropertyName(out PropertyKey key, out CachedKey? cachedKey)
    {
        if (_position >= _text.Length || _text[_position] != '"')
        {
            FailExpected("property name or '}'");
            key = default;
            cachedKey = null;
            return false;
        }

        if (!TryParseKey(out key, out cachedKey))
            return false;

        SkipWhiteSpace();
        if (_position >= _text.Length || _text[_position] != ':')
        {
            FailExpected("':' after property name");
            return false;
        }

        _position++;
        return true;
    }

    private bool TryParseKey(out PropertyKey key, out CachedKey? cachedKey)
    {
        // Short keys without escapes are cached: the objects of an array often have the same keys
        var start = _position + 1;
        var end = _text.AsSpan(start).IndexOfAny(StringSpecialCharacters);
        if (end >= 0 && end <= MaxCachedKeyLength && _text[start + end] == '"')
        {
            var span = _text.AsSpan(start, end);
            _keyCache ??= new Dictionary<string, CachedKey>(StringComparer.Ordinal);
            var lookup = _keyCache.GetAlternateLookup<ReadOnlySpan<char>>();
            if (!lookup.TryGetValue(span, out cachedKey))
            {
                var name = span.ToString();
                cachedKey = new CachedKey(new PropertyKey(name));
                if (_keyCache.Count < MaxCachedKeys)
                {
                    _keyCache.Add(name, cachedKey);
                }
            }

            _position = start + end + 1;
            key = cachedKey.Key;
            return true;
        }

        cachedKey = null;
        if (ParseString() is not { } keyName)
        {
            key = default;
            return false;
        }

        key = new PropertyKey(keyName);
        return true;
    }

    /// <summary>Parses a string: the current character is the opening quote. The result is null when the string is not valid.</summary>
    private string? ParseString()
    {
        var text = _text;
        var start = _position + 1;
        var end = text.AsSpan(start).IndexOfAny(StringSpecialCharacters);
        if (end < 0)
        {
            _position = text.Length;
            Fail("Unterminated string");
            return null;
        }

        var position = start + end;
        if (text[position] == '"')
        {
            _position = position + 1;
            JsEngine.EnsureCurrentCanAllocate(end * (long)sizeof(char));
            return text.Substring(start, end);
        }

        var builder = _builder ??= new StringBuilder();
        builder.Clear();
        builder.Append(text, start, end);
        while (true)
        {
            if (position - _lastWorkCheck >= WorkCheckInterval)
            {
                CountWork(position);
            }

            if (position >= text.Length)
            {
                _position = position;
                Fail("Unterminated string");
                return null;
            }

            var c = text[position];
            if (c == '"')
            {
                _position = position + 1;
                JsEngine.EnsureCurrentCanAllocate(builder.Length * (long)sizeof(char));
                return builder.ToString();
            }

            if (c < 0x20)
            {
                _position = position;
                Fail("Bad control character in string literal");
                return null;
            }

            if (c != '\\')
            {
                // Copy the characters up to the next special character
                var next = text.AsSpan(position).IndexOfAny(StringSpecialCharacters);
                if (next < 0)
                {
                    _position = text.Length;
                    Fail("Unterminated string");
                    return null;
                }

                builder.Append(text, position, next);
                position += next;
                continue;
            }

            position++;
            if (position >= text.Length)
            {
                _position = position;
                Fail("Unterminated string");
                return null;
            }

            switch (text[position])
            {
                case '"':
                    builder.Append('"');
                    break;
                case '\\':
                    builder.Append('\\');
                    break;
                case '/':
                    builder.Append('/');
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'u':
                    var value = 0;
                    for (var i = 1; i <= 4; i++)
                    {
                        var digit = position + i < text.Length ? GetHexValue(text[position + i]) : -1;
                        if (digit < 0)
                        {
                            _position = position + i;
                            Fail("Bad Unicode escape");
                            return null;
                        }

                        value = (value << 4) | digit;
                    }

                    builder.Append((char)value);
                    position += 4;
                    break;
                default:
                    _position = position;
                    Fail("Bad escaped character");
                    return null;
            }

            position++;
        }
    }

    private static int GetHexValue(char c)
    {
        return c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1,
        };
    }

    /// <summary>Parses a number: -? (0 | [1-9][0-9]*) (. [0-9]+)? ([eE] [+-]? [0-9]+)? The result is the <see cref="ThrowCompletion"/> of the error when it is not valid.</summary>
    private JsValue ParseNumber()
    {
        var text = _text;
        var start = _position;
        var position = start;
        var negative = text[position] == '-';
        if (negative)
        {
            position++;
            if (position >= text.Length || !char.IsAsciiDigit(text[position]))
            {
                _position = position;
                return Fail("No number after minus sign");
            }
        }

        long integer = 0;
        var integerStart = position;
        if (text[position] == '0')
        {
            position++;
        }
        else
        {
            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                integer = (integer * 10) + (text[position] - '0');
                position++;
                if (position - integerStart > 15)
                    break;
            }

            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                position++;
            }
        }

        var isInteger = true;
        if (position < text.Length && text[position] == '.')
        {
            isInteger = false;
            position++;
            if (position >= text.Length || !char.IsAsciiDigit(text[position]))
            {
                _position = position;
                return Fail("Unterminated fractional number");
            }

            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                position++;
            }
        }

        if (position < text.Length && (text[position] == 'e' || text[position] == 'E'))
        {
            isInteger = false;
            position++;
            if (position < text.Length && (text[position] == '+' || text[position] == '-'))
            {
                position++;
            }

            if (position >= text.Length || !char.IsAsciiDigit(text[position]))
            {
                _position = position;
                return Fail("Exponent part is missing a number");
            }

            while (position < text.Length && char.IsAsciiDigit(text[position]))
            {
                position++;
            }
        }

        _position = position;

        // At most 15 digits: the integer is exact
        if (isInteger && position - integerStart <= 15)
        {
            double result = integer;
            return negative ? -result : result;
        }

        return double.Parse(text.AsSpan(start, position - start), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
    }

    private bool TryReadLiteral(string literal)
    {
        if (string.CompareOrdinal(_text, _position, literal, 0, literal.Length) == 0)
        {
            _position += literal.Length;
            return true;
        }

        // Report the first character that does not match
        while (_position < _text.Length && _text[_position] == literal[0])
        {
            _position++;
            literal = literal[1..];
        }

        FailUnexpectedToken();
        return false;
    }

    private void SkipWhiteSpace()
    {
        var text = _text;
        var position = _position;
        while (position < text.Length && text[position] is ' ' or '\t' or '\n' or '\r')
        {
            position++;
        }

        _position = position;
    }

    private JsValue FailExpected(string expected) => _position >= _text.Length ? FailUnexpectedEnd() : Fail("Expected " + expected);

    private JsValue FailUnexpectedToken()
    {
        if (_position >= _text.Length)
            return FailUnexpectedEnd();

        var c = _text[_position];
        return Fail(c < 0x20 || char.IsSurrogate(c) ? $"Unexpected character U+{(int)c:X4}" : $"Unexpected token '{c}'");
    }

    private JsValue FailUnexpectedEnd() => _error = ThrowHelper.ReturnSyntaxError("Unexpected end of JSON input");

    /// <summary>Creates the SyntaxError of the text (<see cref="_error"/>), whose message has the position, the line and the column of the error.</summary>
    private JsValue Fail(string message, bool inJson = true)
    {
        var line = 1;
        var lineStart = 0;
        var position = Math.Min(_position, _text.Length);
        for (var i = 0; i < position; i++)
        {
            if (_text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return _error = ThrowHelper.ReturnSyntaxError(string.Create(CultureInfo.InvariantCulture, $"{message}{(inJson ? " in JSON" : "")} at position {position} (line {line} column {position - lineStart + 1})"));
    }

    /// <summary>A key of the cache of the keys, and the last shape transition that added it to an object.</summary>
    private sealed class CachedKey(PropertyKey key)
    {
        public PropertyKey Key { get; } = key;

        public Shape? TransitionFrom { get; set; }

        public Shape? TransitionTo { get; set; }
    }

    /// <summary>An array or an object being parsed.</summary>
    private struct Frame
    {
        public Frame(JsObject obj, PropertyKey key, CachedKey? cachedKey, Dictionary<PropertyKey, JsonParseRecord>? entries)
        {
            Object = obj;
            Key = key;
            CachedKey = cachedKey;
            Entries = entries;
        }

        public Frame(int elementsStart, int recordsStart)
        {
            ElementsStart = elementsStart;
            RecordsStart = recordsStart;
        }

        /// <summary>The object, or null for an array (its elements are at the end of the shared element list).</summary>
        public JsObject? Object;

        /// <summary>The key of the property whose value is being parsed.</summary>
        public PropertyKey Key;

        /// <summary>The entry of the key in the cache of the keys, if any.</summary>
        public CachedKey? CachedKey;

        public Dictionary<PropertyKey, JsonParseRecord>? Entries;

        public int ElementsStart;

        public int RecordsStart;
    }
}
